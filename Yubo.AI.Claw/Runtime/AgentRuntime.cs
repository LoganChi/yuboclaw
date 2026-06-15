using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Yubo.AI.Claw;

public sealed class AgentRuntime : IAgentRuntime
{
    private const int DefaultMaxIterations = 10;
    private const int MaxLlmRetries = 5;

    private readonly IChatClient _chatClient;
    private readonly Dictionary<string, ITool> _tools;
    private readonly IReadOnlyList<IToolHook> _hooks;
    private readonly IToolGovernanceService? _governanceService;
    private readonly ChatOptions? _chatOptions;
    private volatile string? _systemPrompt;
    private readonly int _maxIterations;
    private readonly int? _maxHistoryTurns;
    private readonly int? _maxTotalTokens;
    private readonly CircuitBreaker? _circuitBreaker;
    private readonly CompactionPolicy? _compactionPolicy;
    private RolloutWriter? _rolloutWriter;

    /// <summary>注入 RolloutWriter 以记录事件日志。可在运行时动态设置。</summary>
    public void SetRolloutWriter(RolloutWriter? writer) => _rolloutWriter = writer;

    /// <summary>获取当前的 RolloutWriter（TurnEngine 需要访问）。</summary>
    public RolloutWriter? GetRolloutWriter() => _rolloutWriter;

    public AgentRuntime(IChatClient chatClient)
        : this(chatClient, [], null, [], null, null, null, null) { }

    public AgentRuntime(IChatClient chatClient, string? systemPrompt)
        : this(chatClient, [], systemPrompt, [], null, null, null, null) { }

    public AgentRuntime(IChatClient chatClient, IReadOnlyList<ITool> tools)
        : this(chatClient, tools, null, [], null, null, null, null) { }

    public AgentRuntime(
        IChatClient chatClient,
        IReadOnlyList<ITool> tools,
        string? systemPrompt)
        : this(chatClient, tools, systemPrompt, [], null, null, null, null) { }

    public AgentRuntime(
        IChatClient chatClient,
        IReadOnlyList<ITool> tools,
        string? systemPrompt,
        IReadOnlyList<IToolHook> hooks,
        IToolGovernanceService? governanceService = null,
        int? maxHistoryTurns = null,
        int? maxTotalTokens = null,
        CircuitBreaker? circuitBreaker = null,
        int? maxIterations = null,
        CompactionPolicy? compactionPolicy = null,
        ToolExposure maxExposure = ToolExposure.Direct)
    {
        _chatClient = chatClient;
        // 按 Exposure 过滤：只注册可见的工具
        var visibleTools = tools.Where(t => t.Exposure <= maxExposure).ToList();
        _tools = visibleTools.ToDictionary(t => t.Name);
        _hooks = hooks;
        _governanceService = governanceService;
        _systemPrompt = string.IsNullOrWhiteSpace(systemPrompt) ? null : systemPrompt;
        _maxIterations = maxIterations ?? DefaultMaxIterations;
        _maxHistoryTurns = maxHistoryTurns;
        _maxTotalTokens = maxTotalTokens;
        _circuitBreaker = circuitBreaker;
        _compactionPolicy = compactionPolicy;

        if (visibleTools.Count > 0)
        {
            _chatOptions = new ChatOptions();
            _chatOptions.Tools ??= [];
            foreach (var tool in visibleTools)
            {
                _chatOptions.Tools.Add(new ToolWrapper(tool));
            }
        }
    }

    public CircuitState CircuitBreakerState => _circuitBreaker?.State ?? CircuitState.Closed;

    /// <summary>热重载时更新 system prompt（线程安全）。</summary>
    public void UpdateSystemPrompt(string? newPrompt)
        => _systemPrompt = string.IsNullOrWhiteSpace(newPrompt) ? null : newPrompt;

    public async Task<string> RunAsync(
        Session session,
        string userMessage,
        CancellationToken ct,
        ToolApprovalCallback? approvalCallback = null,
        string? systemPromptSuffix = null,
        int? maxIterations = null,
        ToolGuardCallback? toolGuard = null)
    {
        session.AddHistory(ChatTurn.User(userMessage));
        TrimHistoryIfNeeded(session);
        _rolloutWriter?.Enqueue(new MessageItem { Role = "user", Content = userMessage });

        var effectivePrompt = systemPromptSuffix != null
            ? (_systemPrompt ?? "") + "\n\n" + systemPromptSuffix
            : _systemPrompt;
        var messages = BuildMessages(session, effectivePrompt);

        var iterations = maxIterations ?? _maxIterations;
        var recentToolSignatures = new Queue<string>(3);

        for (var i = 0; i < iterations; i++)
        {
            // 上下文压缩检查：活跃 token 超过阈值时自动压缩
            if (i > 0 && ShouldCompact(session))
            {
                await CompactAsync(session, ct);
                // 压缩后需要重新构建消息
                messages = BuildMessages(session, effectivePrompt);
            }

            var response = await GetChatResponseAsync(messages, ct);
            var assistantMessage = response.Messages.FirstOrDefault();
            if (assistantMessage == null)
            {
                return string.Empty;
            }

            ApplyUsage(session, response.Usage);
            if (IsTokenBudgetExceeded(session))
            {
                return "[token budget exceeded]";
            }

            var toolCalls = assistantMessage.Contents.OfType<FunctionCallContent>().ToList();
            if (toolCalls.Count == 0)
            {
                var text = assistantMessage.Text ?? string.Empty;
                session.AddHistory(ChatTurn.Assistant(text));
                _rolloutWriter?.Enqueue(new MessageItem { Role = "assistant", Content = text });
                return text;
            }

            messages.Add(assistantMessage);

            // 执行前预检：Guard 快速过滤预算/限流
            if (toolGuard != null)
            {
                foreach (var tc in toolCalls)
                {
                    var preArgs = tc.Arguments != null ? JsonSerializer.Serialize(tc.Arguments) : "{}";
                    if (!await toolGuard(tc.Name!, preArgs, ct))
                        return "[guard terminated]";
                }
            }

            // 执行前：重复检测（在执行前拦截，避免浪费工具调用）
            foreach (var tc in toolCalls)
            {
                var args = tc.Arguments != null ? JsonSerializer.Serialize(tc.Arguments) : "{}";
                _rolloutWriter?.Enqueue(new ToolCallItem { ToolName = tc.Name!, Arguments = args, CallId = tc.CallId });
                var repetitionResult = CheckRepetition(recentToolSignatures, tc.Name!, args);
                if (repetitionResult is not null)
                    return repetitionResult;
            }

            var toolResults = await ExecuteToolCallsAsync(session, toolCalls, approvalCallback, ct);
            messages.Add(new ChatMessage(ChatRole.Tool, toolResults));
        }

        return "[max iterations exceeded]";
    }

    public async IAsyncEnumerable<AgentStreamEvent> RunStreamingAsync(
        Session session,
        string userMessage,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct,
        ToolApprovalCallback? approvalCallback = null,
        string? systemPromptSuffix = null,
        int? maxIterations = null,
        ToolGuardCallback? toolGuard = null)
    {
        session.AddHistory(ChatTurn.User(userMessage));
        TrimHistoryIfNeeded(session);
        _rolloutWriter?.Enqueue(new MessageItem { Role = "user", Content = userMessage });

        var effectivePrompt = systemPromptSuffix != null
            ? (_systemPrompt ?? "") + "\n\n" + systemPromptSuffix
            : _systemPrompt;
        var messages = BuildMessages(session, effectivePrompt);

        var iterations = maxIterations ?? _maxIterations;
        var recentToolSignatures = new Queue<string>(3);

        for (var i = 0; i < iterations; i++)
        {
            // 上下文压缩检查：活跃 token 超过阈值时自动压缩
            if (i > 0 && ShouldCompact(session))
            {
                await CompactAsync(session, ct);
                messages = BuildMessages(session, effectivePrompt);
            }

            var textBuffer = new StringBuilder();
            var updates = new List<ChatResponseUpdate>();

            await foreach (var update in GetStreamingResponseAsync(messages, ct))
            {
                updates.Add(update);
                if (!string.IsNullOrEmpty(update.Text))
                {
                    textBuffer.Append(update.Text);
                    yield return AgentStreamEvent.TextDelta(update.Text);
                }
            }

            var functionCalls = AccumulateFunctionCalls(updates);

            // 流式模式下从 ChatResponseUpdate.Contents 中提取 UsageContent（通常在最后一个 update）
            UsageDetails? streamingUsage = null;
            foreach (var upd in updates)
            {
                var usageContent = upd.Contents?.OfType<UsageContent>().FirstOrDefault();
                if (usageContent?.Details != null)
                    streamingUsage = usageContent.Details;
            }
            if (streamingUsage != null)
                ApplyUsage(session, streamingUsage);

            // 无工具调用 → 最终文本响应，循环结束
            if (functionCalls.Count == 0)
            {
                var text = textBuffer.ToString();
                if (!string.IsNullOrEmpty(text))
                {
                    session.AddHistory(ChatTurn.Assistant(text));
                    _rolloutWriter?.Enqueue(new MessageItem { Role = "assistant", Content = text });
                }

                yield return AgentStreamEvent.Complete();
                yield break;
            }

            // 构建带工具调用的 assistant 消息
            var assistantContents = new List<AIContent>();
            if (textBuffer.Length > 0)
            {
                assistantContents.Add(new TextContent(textBuffer.ToString()));
            }

            assistantContents.AddRange(functionCalls);
            messages.Add(new ChatMessage(ChatRole.Assistant, assistantContents));

            // 逐个执行工具
            var toolResults = new List<AIContent>();
            foreach (var toolCall in functionCalls)
            {
                var argumentsJson = toolCall.Arguments != null
                    ? JsonSerializer.Serialize(toolCall.Arguments)
                    : "{}";

                // 执行前：重复检测（在执行前拦截，避免浪费工具调用）
                var repetitionResult = CheckRepetition(recentToolSignatures, toolCall.Name!, argumentsJson);
                if (repetitionResult is not null)
                {
                    yield return AgentStreamEvent.LimitReached(repetitionResult);
                    yield break;
                }

                // 执行前：Guard 检查（预算/限流）
                if (toolGuard != null && !await toolGuard(toolCall.Name!, argumentsJson, ct))
                {
                    yield return AgentStreamEvent.LimitReached("guard_terminated");
                    yield break;
                }

                _rolloutWriter?.Enqueue(new ToolCallItem { ToolName = toolCall.Name!, Arguments = argumentsJson, CallId = toolCall.CallId });

                yield return AgentStreamEvent.ToolStarted(toolCall.Name);

                if (_tools.TryGetValue(toolCall.Name, out var tool) &&
                    tool is IStreamingTool streamingTool)
                {
                    // 流式工具：逐块推送
                    var fullResult = new StringBuilder();
                    await foreach (var chunk in streamingTool.ExecuteStreamingAsync(argumentsJson, ct))
                    {
                        fullResult.Append(chunk);
                        yield return AgentStreamEvent.ToolDelta(toolCall.Name, chunk);
                    }

                    toolResults.Add(new FunctionResultContent(toolCall.CallId, fullResult.ToString()));
                    yield return AgentStreamEvent.ToolCompleted(toolCall.Name, "success", fullResult.ToString());
                }
                else
                {
                    // 普通工具：一次性执行
                    var result = await ExecuteToolAsync(session, toolCall, approvalCallback, ct);
                    toolResults.Add(new FunctionResultContent(toolCall.CallId, result));
                    yield return AgentStreamEvent.ToolCompleted(toolCall.Name, "success", result);
                }
            }

            // 将工具结果喂回 LLM，继续循环
            messages.Add(new ChatMessage(ChatRole.Tool, toolResults));
        }

        // for 循环正常结束 = 达到 max iterations 上限
        yield return AgentStreamEvent.LimitReached("max_iterations_exceeded");
    }

    /// <summary>
    /// 从流式响应的 updates 中累积完整的 FunctionCallContent。
    /// OpenAI 兼容 API 在流式模式下分片发送工具调用参数，
    /// 取每个 CallId 的最后一个 update（参数最完整）。
    /// </summary>
    private static List<FunctionCallContent> AccumulateFunctionCalls(
        IReadOnlyList<ChatResponseUpdate> updates)
    {
        var callsByKey = new Dictionary<string, FunctionCallContent>();

        foreach (var update in updates)
        {
            foreach (var fc in update.Contents.OfType<FunctionCallContent>())
            {
                var key = fc.CallId ?? fc.Name;
                if (string.IsNullOrEmpty(key)) continue;

                // 后出现的 update 参数更完整，直接覆盖
                callsByKey[key] = fc;
            }
        }

        return callsByKey.Values
            .Where(fc => !string.IsNullOrEmpty(fc.Name))
            .ToList();
    }

    private async Task<ChatResponse> GetChatResponseAsync(IReadOnlyList<ChatMessage> messages, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                if (_circuitBreaker == null)
                    return await _chatClient.GetResponseAsync(messages, _chatOptions, ct);

                return await _circuitBreaker.ExecuteAsync(
                    innerCt => _chatClient.GetResponseAsync(messages, _chatOptions, innerCt),
                    ct);
            }
            catch (Exception ex) when (IsTransientLlmError(ex) && attempt < MaxLlmRetries)
            {
                var delay = TimeSpan.FromSeconds(Math.Pow(2, attempt))
                          + TimeSpan.FromMilliseconds(Random.Shared.Next(0, 1000));
                var msg = ex.Message.Length > 80 ? ex.Message[..80] + "..." : ex.Message;
                Console.WriteLine(
                    $"[AgentRuntime] LLM 请求失败 ({attempt + 1}/{MaxLlmRetries}), " +
                    $"{(int)delay.TotalSeconds}s 后重试: {msg}");
                await Task.Delay(delay, ct);
            }
        }
    }

    private async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IReadOnlyList<ChatMessage> messages,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        List<ChatResponseUpdate> updates;

        if (_circuitBreaker == null)
        {
            updates = await GetStreamedUpdatesWithRetryAsync(messages, ct);
        }
        else
        {
            updates = await _circuitBreaker.ExecuteAsync(async innerCt =>
            {
                var buffered = new List<ChatResponseUpdate>();
                await foreach (var update in _chatClient.GetStreamingResponseAsync(messages, _chatOptions, innerCt))
                {
                    buffered.Add(update);
                }

                return buffered;
            }, ct);
        }

        foreach (var update in updates)
        {
            yield return update;
        }
    }

    /// <summary>流式获取 LLM 响应（带 429 重试）。缓冲后一次性返回，避免 yield return 与 try-catch 冲突。</summary>
    private async Task<List<ChatResponseUpdate>> GetStreamedUpdatesWithRetryAsync(
        IReadOnlyList<ChatMessage> messages, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                var buffered = new List<ChatResponseUpdate>();
                await foreach (var update in _chatClient.GetStreamingResponseAsync(messages, _chatOptions, ct))
                    buffered.Add(update);
                return buffered;
            }
            catch (Exception ex) when (IsTransientLlmError(ex) && attempt < MaxLlmRetries)
            {
                var delay = TimeSpan.FromSeconds(Math.Pow(2, attempt))
                          + TimeSpan.FromMilliseconds(Random.Shared.Next(0, 1000));
                var msg = ex.Message.Length > 80 ? ex.Message[..80] + "..." : ex.Message;
                Console.WriteLine(
                    $"[AgentRuntime] LLM 流式请求失败 ({attempt + 1}/{MaxLlmRetries}), " +
                    $"{(int)delay.TotalSeconds}s 后重试: {msg}");
                await Task.Delay(delay, ct);
            }
        }
    }

    private async Task<List<AIContent>> ExecuteToolCallsAsync(
        Session session,
        IReadOnlyList<FunctionCallContent> toolCalls,
        ToolApprovalCallback? approvalCallback,
        CancellationToken ct)
    {
        var tasks = toolCalls
            .Select(async toolCall =>
            {
                var result = await ExecuteToolAsync(session, toolCall, approvalCallback, ct);
                return (AIContent)new FunctionResultContent(toolCall.CallId, result);
            })
            .ToArray();

        var results = await Task.WhenAll(tasks);
        return results.ToList();
    }

    private async Task<string> ExecuteToolAsync(
        Session session,
        FunctionCallContent toolCall,
        ToolApprovalCallback? approvalCallback,
        CancellationToken ct)
    {
        if (!_tools.TryGetValue(toolCall.Name, out var tool))
        {
            var errMsg = $"Error: Unknown tool '{toolCall.Name}'";
            _rolloutWriter?.Enqueue(new ToolResultItem { CallId = toolCall.CallId, ToolName = toolCall.Name!, Result = errMsg, Failed = true });
            return errMsg;
        }

        var argumentsJson = toolCall.Arguments != null
            ? JsonSerializer.Serialize(toolCall.Arguments)
            : "{}";

        var governanceContext = new ToolGovernanceContext
        {
            ToolName = toolCall.Name,
            Arguments = argumentsJson,
            RiskLevel = ToolRiskLevel.Low,
            Session = session
        };

        var governanceDecision = _governanceService != null
            ? await _governanceService.AuthorizeAsync(governanceContext, ct)
            : new GovernanceDecision { Action = GovernanceAction.Allow };

        if (governanceDecision.Action == GovernanceAction.Block)
        {
            var blocked = $"Tool blocked by governance: {governanceDecision.Reason}";
            await RecordGovernanceResultAsync(
                governanceContext,
                governanceDecision,
                CreateExecutionResult(false, null, "governance_block", blocked, TimeSpan.Zero),
                ct);
            return blocked;
        }

        if (governanceDecision.Action == GovernanceAction.RequireApproval)
        {
            var approved = approvalCallback != null &&
                           await approvalCallback(toolCall.Name, argumentsJson, ct);
            if (!approved)
            {
                var denied = "Tool execution denied by approval.";
                await RecordGovernanceResultAsync(
                    governanceContext,
                    governanceDecision,
                    CreateExecutionResult(false, null, "approval_denied", denied, TimeSpan.Zero),
                    ct);
                return denied;
            }
        }

        // 检查 IToolActionDescriptorProvider → IsMutation/RequiresApproval
        if (tool is IToolActionDescriptorProvider descriptorProvider && _governanceService == null)
        {
            var descriptor = descriptorProvider.ResolveActionDescriptor(argumentsJson);
            if (descriptor.RequiresApproval)
            {
                var approved = approvalCallback != null &&
                               await approvalCallback(toolCall.Name, argumentsJson, ct);
                if (!approved)
                {
                    return "Tool execution denied: action requires approval.";
                }
            }
        }

        foreach (var hook in _hooks)
        {
            var hookResult = await hook.BeforeExecuteAsync(toolCall.Name, argumentsJson, ct);
            if (!hookResult.Allowed)
            {
                var blockedResult = $"Tool execution blocked by hook '{hook.Name}'.";
                await RunAfterHooksAsync(toolCall.Name, argumentsJson, blockedResult, TimeSpan.Zero, failed: true, ct);
                await RecordGovernanceResultAsync(
                    governanceContext,
                    governanceDecision,
                    CreateExecutionResult(false, null, "hook_blocked", blockedResult, TimeSpan.Zero),
                    ct);
                return blockedResult;
            }
            if (hookResult.ModifiedArguments != null)
            {
                argumentsJson = hookResult.ModifiedArguments;
            }
        }

        var stopwatch = Stopwatch.StartNew();
        var failed = false;
        string? result = null;

        try
        {
            // 如果工具实现了 IToolWithContext，传入上下文
            if (tool is IToolWithContext contextTool)
            {
                var context = new ToolExecutionContext
                {
                    Session = session,
                    ToolName = toolCall.Name,
                    ArgumentsJson = argumentsJson
                };
                result = await contextTool.ExecuteAsync(argumentsJson, context, ct);
            }
            else
            {
                result = await tool.ExecuteAsync(argumentsJson, ct);
            }
            return result;
        }
        catch (Exception ex)
        {
            failed = true;
            await RecordGovernanceResultAsync(
                governanceContext,
                governanceDecision,
                CreateExecutionResult(false, null, "tool_failed", ex.Message, stopwatch.Elapsed),
                ct);
            throw;
        }
        finally
        {
            stopwatch.Stop();
            _rolloutWriter?.Enqueue(new ToolResultItem
            {
                CallId = toolCall.CallId,
                ToolName = toolCall.Name!,
                Result = result ?? string.Empty,
                Failed = failed
            });
            await RunAfterHooksAsync(toolCall.Name, argumentsJson, result ?? string.Empty, stopwatch.Elapsed, failed, ct);
            if (!failed)
            {
                await RecordGovernanceResultAsync(
                    governanceContext,
                    governanceDecision,
                    CreateExecutionResult(true, result, null, null, stopwatch.Elapsed),
                    ct);
            }
        }
    }

    private async ValueTask RunAfterHooksAsync(
        string toolName,
        string argumentsJson,
        string result,
        TimeSpan duration,
        bool failed,
        CancellationToken ct)
    {
        foreach (var hook in _hooks)
        {
            await hook.AfterExecuteAsync(toolName, argumentsJson, result, duration, failed, ct);
        }
    }

    private async ValueTask RecordGovernanceResultAsync(
        ToolGovernanceContext context,
        GovernanceDecision decision,
        ToolGovernanceExecutionResult result,
        CancellationToken ct)
    {
        if (_governanceService != null)
        {
            await _governanceService.RecordResultAsync(context, decision, result, ct);
        }
    }

    private static ToolGovernanceExecutionResult CreateExecutionResult(
        bool succeeded,
        string? result,
        string? failureCode,
        string? failureMessage,
        TimeSpan duration)
    {
        return new ToolGovernanceExecutionResult
        {
            Succeeded = succeeded,
            Result = result,
            FailureCode = failureCode,
            FailureMessage = failureMessage,
            Duration = duration
        };
    }

    private void TrimHistoryIfNeeded(Session session)
    {
        if (_maxHistoryTurns is >= 0)
        {
            session.TrimHistory(_maxHistoryTurns.Value);
        }
    }

    private void ApplyUsage(Session session, UsageDetails? usage)
    {
        if (usage == null)
        {
            return;
        }

        session.AddTokenUsage(
            (int)(usage.InputTokenCount ?? 0),
            (int)(usage.OutputTokenCount ?? 0));

        // 用 API 返回的真实 input token 数更新活跃上下文 token
        if (usage.InputTokenCount.HasValue)
        {
            session.UpdateContextTokens((int)usage.InputTokenCount.Value);
        }
    }

    private bool IsTokenBudgetExceeded(Session session)
    {
        return _maxTotalTokens.HasValue &&
               session.TotalInputTokens + session.TotalOutputTokens > _maxTotalTokens.Value;
    }

    private bool ShouldCompact(Session session)
    {
        return _compactionPolicy?.Enabled == true &&
               session.LastKnownContextTokens >= _compactionPolicy.TriggerTokenThreshold;
    }

    private async Task CompactAsync(Session session, CancellationToken ct)
    {
        var compactor = new ContextCompactor(_chatClient, _compactionPolicy!);
        var result = await compactor.CompactAsync(session, ct,
            trigger: CompactionTrigger.MidTurn,
            rolloutWriter: _rolloutWriter);
        if (result.Success)
        {
            Console.WriteLine(
                $"[AgentRuntime] 上下文压缩完成: {result.TokensBefore} → " +
                $"{session.LastKnownContextTokens} tokens");
        }
        else
        {
            Console.WriteLine(
                $"[AgentRuntime] 上下文压缩失败: {result.ErrorMessage}");
        }
    }

    /// <summary>
    /// 重复检测：相同 tool+args 连续触发阈值次 → 判定为死循环。
    /// 返回 null 表示正常，返回错误字符串表示检测到重复。
    /// </summary>
    private static string? CheckRepetition(Queue<string> recentToolSignatures, string toolName, string args)
    {
        const int maxSignatureLength = 300;
        var sig = $"{toolName}:{(args.Length > maxSignatureLength ? args[..maxSignatureLength] : args)}";
        recentToolSignatures.Enqueue(sig);
        var threshold = toolName is "image_gen" or "feishu_cli" ? 5 : 3;
        while (recentToolSignatures.Count > threshold) recentToolSignatures.Dequeue();
        if (recentToolSignatures.Count >= threshold && recentToolSignatures.Distinct().Count() == 1)
            return $"[repetition_detected: {toolName}]";
        return null;
    }

    private static List<ChatMessage> BuildMessages(Session session, string? systemPrompt)
    {
        var messages = new List<ChatMessage>();
        if (!string.IsNullOrWhiteSpace(systemPrompt))
        {
            messages.Add(new ChatMessage(ChatRole.System, systemPrompt));
        }

        foreach (var turn in session.History)
        {
            var role = turn.Role switch
            {
                "user" => ChatRole.User,
                "assistant" => ChatRole.Assistant,
                "system" => ChatRole.System,
                _ => ChatRole.User
            };
            messages.Add(new ChatMessage(role, turn.Content));
        }

        return messages;
    }

    /// <summary>判断是否为可重试的瞬态 LLM 错误（429 限流、5xx 服务端错误、超时）。</summary>
    private static bool IsTransientLlmError(Exception ex)
    {
        // ClientResultException (System.ClientModel) — 通过反射检查，避免硬依赖
        var type = ex.GetType();
        if (type.Name == "ClientResultException" && type.Namespace == "System.ClientModel")
        {
            var statusProp = type.GetProperty("Status");
            if (statusProp != null)
            {
                var status = (int)statusProp.GetValue(ex)!;
                return status is 429 or 500 or 502 or 503;
            }
        }

        // Fallback: 检查消息内容
        var msg = ex.Message;
        return msg.Contains("429")
            || msg.Contains("rate limit", StringComparison.OrdinalIgnoreCase)
            || msg.Contains("速率限制")
            || msg.Contains("timed out", StringComparison.OrdinalIgnoreCase);
    }

    private sealed class ToolWrapper : AIFunction
    {
        private readonly ITool _tool;

        public ToolWrapper(ITool tool)
        {
            _tool = tool;
            Name = tool.Name;
            Description = tool.Description;
            var schema = string.IsNullOrWhiteSpace(tool.ParameterSchema) ? "{}" : tool.ParameterSchema;
            JsonSchema = JsonDocument.Parse(schema).RootElement;
        }

        public override string Name { get; }
        public override string Description { get; }
        public override JsonElement JsonSchema { get; }

        protected override ValueTask<object?> InvokeCoreAsync(
            AIFunctionArguments arguments,
            CancellationToken ct)
        {
            var json = arguments != null
                ? JsonSerializer.Serialize(arguments)
                : "{}";
            return new ValueTask<object?>(_tool.ExecuteAsync(json, ct).GetAwaiter().GetResult());
        }
    }
}
