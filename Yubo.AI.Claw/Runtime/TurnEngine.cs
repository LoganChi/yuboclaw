using Microsoft.Extensions.AI;

namespace Yubo.AI.Claw;

/// <summary>
/// Turn 续期引擎。Goal 模式的入口，包装 AgentRuntime 实现 Turn 自动续期。
///
/// 核心流程：
/// 1. 执行一个 Turn（复用 AgentRuntime，通过 systemPromptSuffix 注入 Goal 上下文）
/// 2. 检查 Goal 状态 → 根据结果决定续期/收尾/停止
/// 3. 续期时注入 ContinuationPrompt 作为 systemPromptSuffix，继续下一个 Turn
///
/// 注意：不再修改 AgentRuntime 的全局 system prompt，通过参数传递避免竞态。
/// </summary>
public sealed class TurnEngine
{
    private readonly AgentRuntime _runtime;
    private readonly GoalStore _goalStore;
    private readonly GoalConfig _config;
    private readonly CompactionPolicy? _compactionPolicy;
    private readonly IChatClient? _chatClient;

    public TurnEngine(AgentRuntime runtime, GoalStore goalStore, GoalConfig config,
        CompactionPolicy? compactionPolicy = null, IChatClient? chatClient = null)
    {
        _runtime = runtime;
        _goalStore = goalStore;
        _config = config;
        _compactionPolicy = compactionPolicy;
        _chatClient = chatClient;
    }

    /// <summary>
    /// Goal 模式运行入口。自动续期直到 Goal Complete / Blocked / BudgetLimited / MaxTurns。
    /// </summary>
    public async Task<string> RunAsync(
        Session session,
        string userMessage,
        Goal goal,
        CancellationToken ct,
        ToolApprovalCallback? approvalCallback = null)
    {
        var result = TurnResult.NeedsContinuation;
        var message = userMessage;
        var isFinalTurn = false;
        var response = string.Empty;
        var toolCallCounts = new Dictionary<string, int>();

        while (result == TurnResult.NeedsContinuation)
        {
            // Turn 开始前：主动触发上下文压缩（带 Goal 上下文保留）
            if (goal.Budget.TurnCount > 0 && ShouldCompact(session))
            {
                await CompactAsync(session, goal, ct);
            }

            // 构建带 Goal 上下文的 system prompt suffix
            var goalPrompt = isFinalTurn
                ? BudgetLimitPrompt.Render(goal)
                : ContinuationPrompt.Render(goal);

            // 执行一个 Turn
            var inputBefore = session.TotalInputTokens;
            var outputBefore = session.TotalOutputTokens;

            // 每个 Turn 重置单工具计数
            toolCallCounts.Clear();

            response = await _runtime.RunAsync(
                session, message, ct, approvalCallback,
                systemPromptSuffix: goalPrompt,
                toolGuard: CreateGuard(goal, toolCallCounts));

            // 记录 Token 消耗
            var deltaTokens = (session.TotalInputTokens - inputBefore)
                            + (session.TotalOutputTokens - outputBefore);
            lock (goal)
            {
                goal.Budget.RecordTurn(deltaTokens);
            }

            // 保存 Goal 进度
            await _goalStore.SaveAsync(goal, ct);

            // 判断结果
            result = EvaluateTurn(goal, response);

            if (result == TurnResult.BudgetExceeded && !isFinalTurn)
            {
                isFinalTurn = true;
                result = TurnResult.NeedsContinuation;
                message = "请根据系统提示收尾当前工作。";
                continue;
            }

            if (result == TurnResult.NeedsContinuation)
            {
                message = $"[Goal 续期 - 第 {goal.Budget.TurnCount + 1} Turn] 请继续执行目标。";
            }
        }

        return BuildFinalResponse(goal, result, response);
    }

    /// <summary>
    /// 流式 Goal 模式运行。每个 Turn 的流式事件通过 IAsyncEnumerable 传递。
    /// </summary>
    public async IAsyncEnumerable<AgentStreamEvent> RunStreamingAsync(
        Session session,
        string userMessage,
        Goal goal,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct,
        ToolApprovalCallback? approvalCallback = null)
    {
        var result = TurnResult.NeedsContinuation;
        var message = userMessage;
        var isFinalTurn = false;
        var toolCallCounts = new Dictionary<string, int>();

        while (result == TurnResult.NeedsContinuation)
        {
            // Turn 开始前：主动触发上下文压缩（带 Goal 上下文保留）
            if (goal.Budget.TurnCount > 0 && ShouldCompact(session))
            {
                await CompactAsync(session, goal, ct);
            }

            var goalPrompt = isFinalTurn
                ? BudgetLimitPrompt.Render(goal)
                : ContinuationPrompt.Render(goal);

            var inputBefore = session.TotalInputTokens;
            var outputBefore = session.TotalOutputTokens;

            // 每个 Turn 重置单工具计数
            toolCallCounts.Clear();

            string? limitReason = null;
            await foreach (var evt in _runtime.RunStreamingAsync(
                session, message, ct, approvalCallback,
                systemPromptSuffix: goalPrompt,
                toolGuard: CreateGuard(goal, toolCallCounts)))
            {
                yield return evt;
                if (evt.Type == "limit_reached")
                    limitReason = evt.Text;
            }

            var deltaTokens = (session.TotalInputTokens - inputBefore)
                            + (session.TotalOutputTokens - outputBefore);
            lock (goal)
            {
                goal.Budget.RecordTurn(deltaTokens);
            }

            await _goalStore.SaveAsync(goal, ct);

            // 写入 TurnContext 快照到 Rollout（用于重建时恢复 token 统计）
            _runtime.GetRolloutWriter()?.Enqueue(new TurnContextItem
            {
                TurnNumber = goal.Budget.TurnCount,
                GoalId = goal.Id,
                TotalInputTokens = session.TotalInputTokens,
                TotalOutputTokens = session.TotalOutputTokens,
                ContextTokens = session.LastKnownContextTokens
            });

            result = EvaluateTurn(goal, limitReason ?? "");

            if (result == TurnResult.BudgetExceeded && !isFinalTurn)
            {
                isFinalTurn = true;
                result = TurnResult.NeedsContinuation;
                message = "请根据系统提示收尾当前工作。";
                continue;
            }

            if (result == TurnResult.NeedsContinuation)
            {
                message = $"[Goal 续期 - 第 {goal.Budget.TurnCount + 1} Turn] 请继续执行目标。";
            }
        }

        yield return AgentStreamEvent.GoalTurnCompleted(goal.State.ToString(), goal.Budget.TurnCount);
    }

    /// <summary>
    /// 评估 Turn 结果。检查 Goal 状态、预算、阻塞检测。
    /// </summary>
    private TurnResult EvaluateTurn(Goal goal, string response)
    {
        lock (goal)
        {
            // Goal 已完成
            if (goal.State == GoalState.Complete)
                return TurnResult.Completed;

            // Goal 被阻塞
            if (goal.State == GoalState.Blocked)
                return TurnResult.Blocked;

            // Goal 被暂停
            if (goal.State == GoalState.Paused)
                return TurnResult.Completed;

            // 预算耗尽（每次工具调用后已由 Guard 实时检查，此处为安全网）
            if (goal.Budget.IsBudgetExceeded || goal.Budget.IsWallClockExceeded)
                return TurnResult.BudgetExceeded;

            // Turn 上限
            if (goal.Budget.TurnCount >= _config.MaxTurns)
                return TurnResult.MaxTurnsReached;

            // 全局工具调用上限（安全网，正常由 Guard 拦截）
            if (_config.MaxTotalToolCalls > 0 && goal.Budget.TotalToolCalls >= _config.MaxTotalToolCalls)
            {
                goal.State = GoalState.BudgetLimited;
                goal.Summary ??= $"累计工具调用 {goal.Budget.TotalToolCalls} 次达到上限";
                return TurnResult.BudgetExceeded;
            }

            // Guard 终止（预算/限流在工具调用中间触发）
            if (response == "[guard terminated]" || response == "guard_terminated")
            {
                goal.State = GoalState.BudgetLimited;
                goal.Summary ??= $"工具调用被守卫终止，累计 {goal.Budget.TotalToolCalls} 次，消耗 {goal.Budget.ConsumedTokens} tokens";
                return TurnResult.BudgetExceeded;
            }

            // 重复检测：相同工具+参数连续调用
            if (response.StartsWith("[repetition_detected:") || response.StartsWith("repetition_detected:"))
            {
                var toolName = response.Split(' ').Last().TrimEnd(']');
                return CheckBlocked(goal, $"repetition:{toolName}");
            }

            // 阻塞检测：AI 返回了错误字符串
            if (response == "[max iterations exceeded]" || response == "[token budget exceeded]")
            {
                var signature = response == "[max iterations exceeded]"
                    ? "max_iterations"
                    : "token_budget";
                return CheckBlocked(goal, signature);
            }
        }

        // Goal 仍 Active，需要继续
        return TurnResult.NeedsContinuation;
    }

    /// <summary>
    /// 创建工具调用守卫回调。每次工具调用后检查：
    /// 1. Goal Token 预算是否耗尽
    /// 2. 全局工具调用次数是否超限
    /// 3. 单工具调用次数是否超限
    /// </summary>
    private ToolGuardCallback CreateGuard(Goal goal, Dictionary<string, int> toolCallCounts)
    {
        return (toolName, arguments, ct) =>
        {
            lock (goal)
            {
                goal.Budget.TotalToolCalls++;

                // 预算检查
                if (goal.Budget.IsBudgetExceeded || goal.Budget.IsWallClockExceeded)
                    return new ValueTask<bool>(false);

                // 全局工具调用上限
                if (_config.MaxTotalToolCalls > 0 && goal.Budget.TotalToolCalls >= _config.MaxTotalToolCalls)
                    return new ValueTask<bool>(false);

                // 单工具调用上限
                var count = toolCallCounts.GetValueOrDefault(toolName, 0) + 1;
                toolCallCounts[toolName] = count;
                if (count >= _config.PerToolCallLimit)
                    return new ValueTask<bool>(false);
            }

            return new ValueTask<bool>(true);
        };
    }

    /// <summary>
    /// 阻塞检测：连续 N 次相同签名触发 Blocked。
    /// </summary>
    private TurnResult CheckBlocked(Goal goal, string signature)
    {
        // 注意：已在 lock(goal) 内调用
        goal.RecentFailureSignatures.Add(signature);

        while (goal.RecentFailureSignatures.Count > _config.BlockedThreshold)
            goal.RecentFailureSignatures.RemoveAt(0);

        if (goal.RecentFailureSignatures.Count >= _config.BlockedThreshold
            && goal.RecentFailureSignatures.All(s => s == signature))
        {
            goal.State = GoalState.Blocked;
            goal.Summary = $"连续 {_config.BlockedThreshold} 次遇到相同阻塞: {signature}";
            return TurnResult.Blocked;
        }

        return TurnResult.NeedsContinuation;
    }

    private static string BuildFinalResponse(Goal goal, TurnResult result, string lastResponse)
    {
        var (turnCount, consumedTokens, summary) = (goal.Budget.TurnCount, goal.Budget.ConsumedTokens, goal.Summary);
        return result switch
        {
            TurnResult.Completed => lastResponse,
            TurnResult.Blocked =>
                $"[Goal Blocked] 目标被阻塞。\n原因：{summary}\n已执行 {turnCount} Turn，消耗 {consumedTokens} tokens。\n\n最后响应：{lastResponse}",
            TurnResult.BudgetExceeded =>
                $"[Goal Budget Exceeded] Token 预算耗尽。\n已执行 {turnCount} Turn，消耗 {consumedTokens} tokens。\n\n进度总结：{summary ?? "无"}\n\n最后响应：{lastResponse}",
            TurnResult.MaxTurnsReached =>
                $"[Goal Max Turns Reached] 达到 Turn 上限。\n已执行 {turnCount} Turn，消耗 {consumedTokens} tokens。\n\n进度总结：{summary ?? "无"}\n\n最后响应：{lastResponse}",
            _ => lastResponse
        };
    }

    private bool ShouldCompact(Session session)
    {
        return _compactionPolicy?.Enabled == true &&
               session.LastKnownContextTokens >= _compactionPolicy.TriggerTokenThreshold;
    }

    private async Task CompactAsync(Session session, Goal goal, CancellationToken ct)
    {
        if (_chatClient == null) return;
        var compactor = new ContextCompactor(_chatClient, _compactionPolicy!);
        var result = await compactor.CompactAsync(session, ct, goal,
            trigger: CompactionTrigger.PreTurn,
            rolloutWriter: _runtime.GetRolloutWriter());
        if (result.Success)
        {
            Console.WriteLine(
                $"[TurnEngine] 上下文压缩完成(Goal保留): {result.TokensBefore} → " +
                $"{session.LastKnownContextTokens} tokens");
        }
    }
}
