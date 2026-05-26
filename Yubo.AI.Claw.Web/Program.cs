using System.ClientModel;
using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using OpenAI;
using Yubo.AI.Claw;

var builder = WebApplication.CreateBuilder(args);

// ── 配置 ────────────────────────────────────────────────
var config = builder.Configuration;
var llmEndpoint = config["LLM:Endpoint"] ?? throw new InvalidOperationException("Missing config: LLM:Endpoint");
var llmApiKey = config["LLM:ApiKey"] ?? throw new InvalidOperationException("Missing config: LLM:ApiKey");
var llmModel = config["LLM:Model"] ?? "glm-5.1";

// ── ChatClient ──────────────────────────────────────────
var openAiOptions = new OpenAIClientOptions { Endpoint = new Uri(llmEndpoint), NetworkTimeout = TimeSpan.FromMinutes(5) };
var openAiClient = new OpenAIClient(new ApiKeyCredential(llmApiKey), openAiOptions);
var chatClient = openAiClient.GetChatClient(llmModel).AsIChatClient();

// ── Memory ──────────────────────────────────────────────
var memoryStore = MemoryStoreFactory.Create(new MemoryConfig
{
    Provider = config["Memory:Provider"] ?? "file",
    StoragePath = config["Memory:StoragePath"] ?? "./memory"
});

// ── Tooling ─────────────────────────────────────────────
var toolingConfig = new ToolingConfig
{
    AllowedReadRoots = config.GetSection("Tools:AllowedReadRoots").Get<string[]>() ?? ["*"],
    AllowedWriteRoots = config.GetSection("Tools:AllowedWriteRoots").Get<string[]>() ?? [],
    AllowShell = bool.TryParse(config["Tools:AllowShell"], out var ash) && ash,
    WebFetchTimeoutSeconds = int.TryParse(config["Tools:WebFetchTimeoutSeconds"], out var wfts) ? wfts : 30,
};

// ── TaskRegistry ────────────────────────────────────────
var taskRegistry = new TaskRegistry();

// ── Goal 模式 ──────────────────────────────────────────
var goalConfig = new GoalConfig
{
    MaxTurns = int.TryParse(config["Goal:MaxTurns"], out var mt) ? mt : 100,
    DefaultBudgetTokens = int.TryParse(config["Goal:DefaultBudgetTokens"], out var dbt) ? dbt : null,
};
var goalStore = new GoalStore(memoryStore);

var tools = new List<ITool>
{
    new FileReadTool(toolingConfig),
    new WebFetchTool(toolingConfig),
    new MemoryNoteTool(memoryStore),
    new MemorySearchTool(memoryStore),
    new MemoryGetTool(memoryStore),
    new TodoTool(taskRegistry),
    new TaskListTool(taskRegistry),
    new TaskOutputTool(taskRegistry),
    new TaskStopTool(taskRegistry),
    // Goal 工具
    new CreateGoalTool(goalStore, goalConfig),
    new GetGoalTool(goalStore),
    new UpdateGoalTool(goalStore, goalConfig),
};

if (toolingConfig.AllowShell)
{
    tools.Add(new ShellTool(toolingConfig));
    tools.Add(new ProcessTool(new ProcessManager(), toolingConfig, taskRegistry));
}

if (toolingConfig.AllowedWriteRoots is { Length: > 0 })
    tools.Add(new FileWriteTool(toolingConfig));

// FeishuCli（可选，需要 lark-cli 认证）
var enableFeishuCli = bool.TryParse(config["FeishuCli:Enabled"], out var efc) && efc;
if (enableFeishuCli)
    tools.Add(new FeishuCliTool());

// ImageGen（可选，需要 SenseNova API Key）
var imageGenKey = config["ImageGen:ApiKey"] ?? Environment.GetEnvironmentVariable("SENSENOVA_API_KEY") ?? "";
if (!string.IsNullOrEmpty(imageGenKey))
{
    tools.Add(new ImageGenTool(new ImageGenConfig
    {
        ApiKey = imageGenKey,
        Model = config["ImageGen:Model"] ?? "sensenova-u1-fast",
        Size = config["ImageGen:Size"] ?? "1024x1024",
        OutputDirectory = Path.Combine(Path.GetTempPath(), "yubo-claw-images")
    }, taskRegistry));
}

// WebSearch（可选，需要 API Key）
var searchApiKey = config["WebSearch:ApiKey"] ?? Environment.GetEnvironmentVariable("TAVILY_API_KEY") ?? "";
if (!string.IsNullOrEmpty(searchApiKey))
{
    tools.Add(new WebSearchTool(new WebSearchConfig
    {
        Provider = config["WebSearch:Provider"] ?? "tavily",
        ApiKey = searchApiKey,
        MaxResults = 5
    }));
}

// ── Skills ─────────────────────────────────────────────
var skillsDir = config["Skills:Directory"] ?? "../Yubo.AI.Claw/Skills";
var skills = SkillLoader.LoadFromDirectory(skillsDir);
var systemPrompt = config["SystemPrompt"] ?? "你是一个有用的AI助手。";
var enrichedPrompt = SkillPromptBuilder.BuildPrompt(systemPrompt, skills);

// ── Hooks ────────────────────────────────────────────────
IToolHook progressHook = new ConsoleProgressHook();

// ── AgentRuntime ────────────────────────────────────────
var compactionPolicy = new CompactionPolicy
{
    TriggerTokenThreshold = int.TryParse(config["Compaction:TriggerTokenThreshold"], out var ttt) ? ttt : 160_000,
    Enabled = !bool.TryParse(config["Compaction:Enabled"], out var ce) || ce,
};
var runtime = new AgentRuntime(chatClient, tools, enrichedPrompt, [progressHook],
    maxHistoryTurns: 30, maxIterations: 30, compactionPolicy: compactionPolicy,
    maxExposure: ToolExposure.OnDemand);

// ── TurnEngine（Goal 模式） ──────────────────────────────
var turnEngine = new TurnEngine(runtime, goalStore, goalConfig, compactionPolicy, chatClient);

// ── Session 存储 ────────────────────────────────────────
var sessions = new ConcurrentDictionary<string, Session>();
var chatLocks = new ConcurrentDictionary<string, SemaphoreSlim>();

// ── JSON 序列化选项（大小写不敏感） ─────────────────────
var JsonOptions = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };

var app = builder.Build();

app.UseStaticFiles();

// ── 飞书 Channel（可选） ────────────────────────────────
FeishuChannel? feishuChannel = null;
var feishuAppId = config["Feishu:AppId"] ?? Environment.GetEnvironmentVariable("FEISHU_APP_ID") ?? "";
var feishuAppSecret = config["Feishu:AppSecret"] ?? Environment.GetEnvironmentVariable("FEISHU_APP_SECRET") ?? "";
var feishuVerificationToken = config["Feishu:VerificationToken"]
    ?? Environment.GetEnvironmentVariable("FEISHU_VERIFICATION_TOKEN") ?? "";
if (!string.IsNullOrEmpty(feishuAppId) && !string.IsNullOrEmpty(feishuAppSecret))
{
    feishuChannel = new FeishuChannel(new FeishuConfig
    {
        AppId = feishuAppId,
        AppSecret = feishuAppSecret,
        BaseUrl = "https://open.feishu.cn",
        TimeoutSeconds = 30
    }, feishuVerificationToken);
    app.Lifetime.ApplicationStopping.Register(() => feishuChannel.Dispose());
}

// ── 飞书 Webhook 端点 ────────────────────────────────────
if (feishuChannel is not null)
{
    app.MapPost("/api/feishu/webhook", async (HttpContext ctx) =>
    {
        using var reader = new StreamReader(ctx.Request.Body);
        var body = await reader.ReadToEndAsync(ctx.RequestAborted);
        Console.WriteLine($"[FeishuWebhook] 收到请求: {Truncate(body, 500)}");

        var result = await feishuChannel.HandleWebhookAsync(body, ctx.RequestAborted);
        Console.WriteLine($"[FeishuWebhook] 解析结果: Challenge={result.Challenge}, IsMessage={result.IsMessageEvent}, IsBot={result.IsBotEvent}, ChatId={result.ChatId}, Text={result.Text}");

        // Challenge URL 验证
        if (result.Challenge is not null)
        {
            ctx.Response.ContentType = "application/json";
            await ctx.Response.WriteAsync($"{{\"challenge\":\"{result.Challenge}\"}}", ctx.RequestAborted);
            return;
        }

        // 非消息事件或 bot 消息，忽略
        if (!result.IsMessageEvent || result.IsBotEvent || string.IsNullOrWhiteSpace(result.Text))
            return;

        // 异步处理 AI 回复（飞书要求 3 秒内返回 200）
        var chatId = result.ChatId!;
        var text = result.Text;
        _ = Task.Run(async () =>
        {
            // 按 chatId 排队，同一聊天的消息顺序处理
            var sem = chatLocks.GetOrAdd(chatId, _ => new SemaphoreSlim(1, 1));
            await sem.WaitAsync();
            try
            {
                var sessionId = $"feishu:{chatId}";
                var session = sessions.GetOrAdd(sessionId, id => new Session("feishu", id));
                Console.WriteLine($"[FeishuWebhook] 开始处理: ChatId={chatId}, Text={text}");

                // 续传：用户说"继续"时，注入续传提示
                var effectiveText = text;
                if (IsContinueRequest(text))
                {
                    effectiveText = "用户要求继续。之前的报告生成流程因超时被中断。请查看已完成的步骤结果，从中断处继续完成报告（创建文档+插入已有的图片）。不要重新搜索或生成已完成的图片。";
                    Console.WriteLine($"[FeishuWebhook] 检测到续传请求，注入续传提示");
                }

                var reply = await RunWithAutoContinueAsync(session, effectiveText);

                // 如果被中断，保存状态并提示用户
                if (reply.Contains("repetition_detected") || reply.Contains("max iterations exceeded"))
                {
                    var continueHint = "报告生成过程中断。回复「继续」可从中断处恢复。";
                    Console.WriteLine($"[FeishuWebhook] 流程中断，保存上下文: {Truncate(reply, 200)}");
                    await feishuChannel.SendAsync(chatId, continueHint, CancellationToken.None);
                    return;
                }

                Console.WriteLine($"[FeishuWebhook] AI 回复: ChatId={chatId}, Reply={Truncate(reply, 200)}");
                await feishuChannel.SendAsync(chatId, reply, CancellationToken.None);
                Console.WriteLine($"[FeishuWebhook] 发送成功: ChatId={chatId}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[FeishuWebhook] AI 处理异常: ChatId={chatId}, Error={ex}");
                await feishuChannel.SendAsync(chatId, "处理出错，回复「继续」可重试。", CancellationToken.None);
            }
            finally
            {
                sem.Release();
            }
        }, CancellationToken.None);
    });
}

// ── Skill 热重载 ────────────────────────────────────────
var enableSkillWatch = bool.TryParse(config["Skills:Watch"], out var sw) && sw;
if (enableSkillWatch)
{
    var skillWatcher = new SkillWatcher(skillsDir, () =>
    {
        var reloaded = SkillLoader.LoadFromDirectory(skillsDir);
        var newPrompt = SkillPromptBuilder.BuildPrompt(systemPrompt, reloaded);
        runtime.UpdateSystemPrompt(newPrompt);
        return reloaded;
    });
    skillWatcher.Start();
    app.Lifetime.ApplicationStopping.Register(() => skillWatcher.Dispose());
}

// ── SSE 聊天端点 ────────────────────────────────────────
app.MapPost("/api/chat/stream", async (HttpContext ctx) =>
{
    using var reader = new StreamReader(ctx.Request.Body);
    var body = await reader.ReadToEndAsync(ctx.RequestAborted);
    var req = JsonSerializer.Deserialize<ChatRequest>(body, JsonOptions);

    if (req is null || string.IsNullOrWhiteSpace(req.Message))
    {
        ctx.Response.StatusCode = 400;
        return;
    }

    var sessionId = req.SessionId ?? Guid.NewGuid().ToString("N");
    var session = sessions.GetOrAdd(sessionId, id => new Session("web", id));

    ctx.Response.ContentType = "text/event-stream";
    ctx.Response.Headers.CacheControl = "no-cache";
    ctx.Response.Headers.Connection = "keep-alive";

    using var cts = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
    cts.CancelAfter(TimeSpan.FromMinutes(5));

    try
    {
        // 检查是否已有活跃 Goal
        var existingGoal = await goalStore.LoadAsync(session.Id, cts.Token);

        if (existingGoal is not null && existingGoal.State == GoalState.Active)
        {
            // 已在 Goal 模式中 → 直接走 TurnEngine
            await foreach (var evt in turnEngine.RunStreamingAsync(
                session, req.Message, existingGoal, cts.Token,
                approvalCallback: (_, _, _) => new ValueTask<bool>(true)))
            {
                var json = JsonSerializer.Serialize(evt);
                await ctx.Response.WriteAsync($"data: {json}\n\n", cts.Token);
                await ctx.Response.Body.FlushAsync(cts.Token);
            }
        }
        else
        {
            // 普通模式 → 检测是否在本次请求中创建了 Goal
            var goalCreated = false;
            await foreach (var evt in runtime.RunStreamingAsync(
                session, req.Message, cts.Token,
                approvalCallback: (_, _, _) => new ValueTask<bool>(true)))
            {
                // 检测 create_goal 工具调用完成
                if (evt.Type == "tool_completed" && evt.ToolName == "create_goal"
                    && evt.ResultStatus == "success")
                {
                    goalCreated = true;
                }

                // Goal 创建后抑制普通模式的 Complete/LimitReached，
                // 由后续 TurnEngine 发出终止信号
                if (goalCreated && (evt.Type == "complete" || evt.Type == "limit_reached"))
                    continue;

                var json = JsonSerializer.Serialize(evt);
                await ctx.Response.WriteAsync($"data: {json}\n\n", cts.Token);
                await ctx.Response.Body.FlushAsync(cts.Token);
            }

            // 如果在本次请求中创建了 Goal → 自动衔接 TurnEngine 续期
            if (goalCreated)
            {
                var newGoal = await goalStore.LoadAsync(session.Id, cts.Token);
                if (newGoal is not null && newGoal.State == GoalState.Active)
                {
                    await foreach (var evt in turnEngine.RunStreamingAsync(
                        session, "继续执行目标", newGoal, cts.Token,
                        approvalCallback: (_, _, _) => new ValueTask<bool>(true)))
                    {
                        var json = JsonSerializer.Serialize(evt);
                        await ctx.Response.WriteAsync($"data: {json}\n\n", cts.Token);
                        await ctx.Response.Body.FlushAsync(cts.Token);
                    }
                }
            }
        }
    }
    catch (OperationCanceledException) { }
});

// ── Session 管理 ────────────────────────────────────────
app.MapGet("/api/sessions", () =>
    sessions.Select(kvp => new { Id = kvp.Key, Turns = kvp.Value.History.Count }).ToList());

app.MapDelete("/api/sessions/{id}", (string id) =>
{
    sessions.TryRemove(id, out _);
    return Results.Ok();
});

app.MapGet("/api/sessions/{id}/stats", (string id) =>
{
    if (!sessions.TryGetValue(id, out var session))
        return Results.NotFound();

    return Results.Ok(new
    {
        session.Id,
        session.TotalInputTokens,
        session.TotalOutputTokens,
        HistoryCount = session.History.Count
    });
});

// ── 工具列表（前端展示） ─────────────────────────────────
app.MapGet("/api/tools", () => tools.Select(t => new { t.Name, t.Description }).ToList());

// ── Goal 管理 API ──────────────────────────────────────
app.MapGet("/api/goal/{sessionId}", async (string sessionId) =>
{
    var goal = await goalStore.LoadAsync(sessionId, CancellationToken.None);
    if (goal is null)
        return Results.NotFound();

    return Results.Ok(new
    {
        goal.Id,
        goal.Description,
        goal.State,
        goal.Summary,
        TurnCount = goal.Budget.TurnCount,
        ConsumedTokens = goal.Budget.ConsumedTokens,
        BudgetTokens = goal.Budget.TotalBudgetTokens,
        goal.CreatedAt,
        goal.UpdatedAt
    });
});

app.MapPost("/api/goal/{sessionId}/pause", async (string sessionId) =>
{
    var goal = await goalStore.LoadAsync(sessionId, CancellationToken.None);
    if (goal is null)
        return Results.NotFound("No goal found.");

    if (goal.State != GoalState.Active)
        return Results.BadRequest($"Cannot pause goal in state {goal.State}.");

    lock (goal) { goal.State = GoalState.Paused; }
    await goalStore.SaveAsync(goal, CancellationToken.None);
    return Results.Ok(new { goal.State });
});

app.MapPost("/api/goal/{sessionId}/resume", async (string sessionId) =>
{
    var goal = await goalStore.LoadAsync(sessionId, CancellationToken.None);
    if (goal is null)
        return Results.NotFound("No goal found.");

    if (goal.State != GoalState.Paused && goal.State != GoalState.Blocked)
        return Results.BadRequest($"Cannot resume goal in state {goal.State}.");

    lock (goal)
    {
        goal.State = GoalState.Active;
        goal.RecentFailureSignatures.Clear();
    }
    await goalStore.SaveAsync(goal, CancellationToken.None);
    return Results.Ok(new { goal.State });
});

// ── SPA fallback ────────────────────────────────────────
app.MapFallbackToFile("index.html");

app.Run($"http://0.0.0.0:{config["Port"] ?? "5000"}");

static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "...";

/// <summary>执行 RunAsync，失败时自动续期（Session 历史保留，AI 可看到上下文继续）。</summary>
async Task<string> RunWithAutoContinueAsync(Session session, string userText)
{
    const int maxAttempts = 3;
    for (var attempt = 0; ; attempt++)
    {
        try
        {
            var msg = attempt == 0
                ? userText
                : "之前的操作因网络问题中断了，请继续完成未完成的工作。不要重复已完成的部分，从中断处继续。";
            return await runtime.RunAsync(session, msg, CancellationToken.None,
                approvalCallback: (_, _, _) => new ValueTask<bool>(true));
        }
        catch (Exception ex) when (attempt < maxAttempts)
        {
            var delay = TimeSpan.FromSeconds(Math.Pow(2, attempt + 1));
            Console.WriteLine(
                $"[FeishuWebhook] 第 {attempt + 1} 次处理失败，{(int)delay.TotalSeconds}s 后自动续期: {ex.Message}");
            await Task.Delay(delay);
        }
    }
}

static bool IsContinueRequest(string text)
{
    var t = text.Trim().ToLowerInvariant();
    return t is "继续" or "continue" or "继续吧" or "接着来" or "接着做" or "继续做"
        || t.StartsWith("继续") && t.Length <= 6;
}

/// <summary>每轮工具调用打印进度到控制台</summary>
file sealed class ConsoleProgressHook : IToolHook
{
    private int _step;
    public string Name => "console_progress";

    public ValueTask<HookResult> BeforeExecuteAsync(string toolName, string arguments, CancellationToken ct)
    {
        _step++;
        var shortArgs = arguments.Length > 120 ? arguments[..120] + "..." : arguments;
        Console.WriteLine($"  [步骤 {_step}] 调用: {toolName}  {shortArgs}");
        return new(HookResult.Allow());
    }

    public ValueTask AfterExecuteAsync(string toolName, string arguments, string result, TimeSpan duration, bool failed, CancellationToken ct)
    {
        var status = failed ? "失败" : "完成";
        var preview = result.Length > 100 ? result[..100] + "..." : result;
        Console.WriteLine($"           {status} ({duration.TotalMilliseconds:F0}ms) → {preview}");
        return ValueTask.CompletedTask;
    }
}

record ChatRequest(string? Message, string? SessionId);
