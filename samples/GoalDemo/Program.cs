using System.ClientModel;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using OpenAI;
using Yubo.AI.Claw;

// ── 配置加载 ──────────────────────────────────────────
var config = new ConfigurationBuilder()
    .SetBasePath(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location)!)
    .AddJsonFile("appsettings.json")
    .Build();

var llmEndpoint = config["LLM:Endpoint"]!;
var llmApiKey = config["LLM:ApiKey"]!;
var llmModel = config["LLM:Model"] ?? "glm-5.1";

Console.OutputEncoding = Encoding.UTF8;
Console.WriteLine("╔══════════════════════════════════════╗");
Console.WriteLine("║   Yubo.AI.Claw — Goal 模式演示      ║");
Console.WriteLine("╚══════════════════════════════════════╝");
Console.WriteLine();
Console.WriteLine("本示例展示两种运行模式：");
Console.WriteLine("  [1] 普通模式 — 单次调用，固定 maxIterations");
Console.WriteLine("  [2] Goal 模式 — TurnEngine 自动续期，直到目标完成");
Console.WriteLine();
Console.Write("选择模式 (1/2): ");
var mode = Console.ReadLine()?.Trim();

// ── 用户输入任务 ──────────────────────────────────────
Console.WriteLine();
Console.WriteLine("请描述你的任务（Goal 模式下建议给出复杂、多步骤的目标）：");
Console.Write("> ");
var task = Console.ReadLine()?.Trim();

if (string.IsNullOrWhiteSpace(task))
{
    Console.WriteLine("任务描述不能为空，退出。");
    return;
}

// ── 创建 ChatClient ──────────────────────────────────
var openAiOptions = new OpenAIClientOptions
{
    Endpoint = new Uri(llmEndpoint),
    NetworkTimeout = TimeSpan.FromMinutes(5)
};
var openAiClient = new OpenAIClient(new ApiKeyCredential(llmApiKey), openAiOptions);
var chatClient = openAiClient.GetChatClient(llmModel).AsIChatClient();

// ── Memory ────────────────────────────────────────────
var memoryStore = new InMemoryStore();

// ── Goal 基础设施 ────────────────────────────────────
var goalConfig = new GoalConfig
{
    MaxTurns = int.TryParse(config["Goal:MaxTurns"], out var mt) ? mt : 10,
    DefaultBudgetTokens = int.TryParse(config["Goal:DefaultBudgetTokens"], out var dbt) ? dbt : null,
};
var goalStore = new GoalStore(memoryStore);

// ── 配置工具集 ────────────────────────────────────────
var toolingConfig = new ToolingConfig
{
    AllowedReadRoots = ["*"],
    AllowedWriteRoots = ["*"],
    AllowShell = true,
    WebFetchTimeoutSeconds = 30
};

var searchApiKey = config["WebSearch:ApiKey"]
    ?? Environment.GetEnvironmentVariable("TAVILY_API_KEY")
    ?? "";

// ── ask_user 回调（Console 交互） ──────────────────────
// Goal 引用在 Goal 模式创建后设置
Goal? currentGoal = null;

async ValueTask<AskUserResponse> AskUserConsoleFunc(AskUserArgs args, string callId, CancellationToken ct)
{
    var answers = new List<AskUserAnswer>();

    // 暂停墙上时钟，等待用户输入不扣预算
    currentGoal?.Budget.PauseWallClock();
    try
    {
        foreach (var q in args.Questions)
        {
            Console.ForegroundColor = ConsoleColor.Yellow;
            Console.WriteLine();
            Console.WriteLine($"  ┌─ 需要确认: {q.Header} ─────────────────");
            Console.WriteLine($"  │ {q.Question}");
            for (var i = 0; i < q.Options.Length; i++)
                Console.WriteLine($"  │   [{i + 1}] {q.Options[i].Label} — {q.Options[i].Description}");
            Console.WriteLine("  │   [0] 其他（自由输入）");
            Console.Write("  │ 请选择: ");
            Console.ResetColor();

            var input = await Task.Run(() =>
            {
                try { return Console.ReadLine(); }
                catch (OperationCanceledException) { return (string?)null; }
            }, ct);

            if (string.IsNullOrEmpty(input))
            {
                answers.Add(new AskUserAnswer { QuestionId = q.Id, Answer = "" });
                continue;
            }

            if (int.TryParse(input.Trim(), out var choice) && choice >= 1 && choice <= q.Options.Length)
            {
                answers.Add(new AskUserAnswer { QuestionId = q.Id, Answer = q.Options[choice - 1].Label });
            }
            else
            {
                answers.Add(new AskUserAnswer { QuestionId = q.Id, Answer = input.Trim() });
            }
        }

        Console.ForegroundColor = ConsoleColor.Yellow;
        Console.WriteLine("  └────────────────────────────────────");
        Console.ResetColor();
    }
    finally
    {
        currentGoal?.Budget.ResumeWallClock();
    }

    return new AskUserResponse { Answers = answers.ToArray() };
}

var tools = new List<ITool>
{
    new FileReadTool(toolingConfig),
    new ListDirectoryTool(toolingConfig),
    new WebFetchTool(toolingConfig),
    new ShellTool(toolingConfig),
    new MemoryNoteTool(memoryStore),
    new MemorySearchTool(memoryStore),
    new MemoryGetTool(memoryStore),
    // Goal 工具（Goal 由代码预创建，AI 通过 get/update 管理）
    new GetGoalTool(goalStore),
    new UpdateGoalTool(goalStore, goalConfig),
    // 用户交互工具
    new AskUserTool(AskUserConsoleFunc),
};

if (!string.IsNullOrEmpty(searchApiKey))
{
    tools.Add(new WebSearchTool(new WebSearchConfig
    {
        Provider = config["WebSearch:Provider"] ?? "tavily",
        ApiKey = searchApiKey,
        MaxResults = 5
    }));
}

// ── System Prompt ─────────────────────────────────────
var systemPrompt = """
    你是一个有用的AI助手，能够使用工具完成复杂任务。

    ## 用户交互
    你可以使用 ask_user 工具向用户提问。当遇到以下情况时，你应该主动提问而不是猜测：
    - 目标描述有歧义，存在多种合理的理解
    - 技术方案有多种选择，且各选择的影响差异显著
    - 需要确认关键决策（如技术栈选型、架构方向、目标范围）
    不要在不确定的情况下自行假设用户意图。
    """;

if (toolingConfig.AllowedWriteRoots is { Length: > 0 })
    tools.Add(new FileWriteTool(toolingConfig));

// ── 进度 Hook ─────────────────────────────────────────
IToolHook progressHook = new GoalDemoProgressHook();

// ── AgentRuntime ──────────────────────────────────────
var runtime = new AgentRuntime(chatClient, tools, systemPrompt, [progressHook], maxHistoryTurns: 30, maxIterations: 20, maxExposure: ToolExposure.OnDemand);

// ── Session ───────────────────────────────────────────
var sessionId = $"demo-{DateTime.Now:yyyyMMdd-HHmmss}";
var session = new Session(sessionId, "demo-user");

Console.WriteLine();
Console.WriteLine($"Session: {sessionId}");
Console.WriteLine(new string('─', 50));

var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

// ESC 键退出
_ = Task.Run(async () =>
{
    while (!cts.Token.IsCancellationRequested)
    {
        try
        {
            if (Console.KeyAvailable && Console.ReadKey(true).Key == ConsoleKey.Escape)
            {
                Console.WriteLine();
                Console.WriteLine("[ESC 退出]");
                cts.Cancel();
                return;
            }
            await Task.Delay(200, cts.Token);
        }
        catch (OperationCanceledException) { return; }
    }
});

try
{
    if (mode == "2")
    {
        // ═══════════════════════════════════════════════
        // Goal 模式：手动创建 Goal → TurnEngine 自动续期
        // ═══════════════════════════════════════════════
        Console.WriteLine("[Goal 模式] 创建目标...");
        Console.WriteLine();

        var goal = new Goal
        {
            SessionId = session.Id,
            Description = task,
            Budget = new GoalBudget
            {
                TotalBudgetTokens = goalConfig.DefaultBudgetTokens
            }
        };
        await goalStore.SaveAsync(goal, cts.Token);
        currentGoal = goal;

        var turnEngine = new TurnEngine(runtime, goalStore, goalConfig);

        Console.WriteLine($"Goal ID:    {goal.Id}");
        Console.WriteLine($"目标描述:   {goal.Description}");
        Console.WriteLine($"Token 预算: {goal.Budget.TotalBudgetTokens?.ToString() ?? "无限制"}");
        Console.WriteLine($"Turn 上限:  {goalConfig.MaxTurns}");
        Console.WriteLine();
        Console.WriteLine("TurnEngine 启动，开始自动续期...（按 ESC 随时退出）");
        Console.WriteLine(new string('─', 50));

        // 使用流式版本，实时输出
        var turnCount = 0;
        await foreach (var evt in turnEngine.RunStreamingAsync(
            session, task, goal, cts.Token,
            approvalCallback: (_, _, _) => new ValueTask<bool>(true)))
        {
            switch (evt.Type)
            {
                case "text_delta":
                    Console.Write(evt.Text);
                    break;
                case "tool_started":
                    Console.WriteLine();
                    Console.ForegroundColor = ConsoleColor.Cyan;
                    Console.WriteLine($"  [工具调用] {evt.ToolName}");
                    Console.ResetColor();
                    break;
                case "ask_user":
                    Console.ForegroundColor = ConsoleColor.DarkYellow;
                    Console.WriteLine($"  [等待用户确认] {evt.Text}");
                    Console.ResetColor();
                    break;
                case "tool_completed":
                    Console.ForegroundColor = ConsoleColor.Green;
                    Console.WriteLine($"  [工具完成] {evt.ToolName}");
                    Console.ResetColor();
                    break;
                case "limit_reached":
                    turnCount++;
                    Console.ForegroundColor = ConsoleColor.Yellow;
                    Console.WriteLine();
                    Console.WriteLine($"  ── Turn {turnCount} 达到迭代上限 ({evt.Text}) ──");
                    Console.ResetColor();
                    break;
                case "complete":
                    turnCount++;
                    Console.ForegroundColor = ConsoleColor.Green;
                    Console.WriteLine();
                    Console.WriteLine($"  ── Turn {turnCount} 完成 ──");
                    Console.ResetColor();
                    break;
                case "goal_turn_completed":
                    Console.ForegroundColor = ConsoleColor.Magenta;
                    Console.WriteLine();
                    Console.WriteLine(new string('═', 50));
                    Console.WriteLine($"  Goal 完成! 状态={evt.Text}, 总 Turn={evt.ResultStatus}");
                    Console.WriteLine(new string('═', 50));
                    Console.ResetColor();
                    break;
            }
        }

        // 输出最终 Goal 状态
        var finalGoal = await goalStore.LoadAsync(session.Id, cts.Token);
        if (finalGoal is not null)
        {
            Console.WriteLine();
            Console.WriteLine("── Goal 最终状态 ─────────────────────");
            Console.WriteLine($"  状态:     {finalGoal.State}");
            Console.WriteLine($"  总结:     {finalGoal.Summary ?? "无"}");
            Console.WriteLine($"  Turn 数:  {finalGoal.Budget.TurnCount}");
            Console.WriteLine($"  消耗:     {finalGoal.Budget.ConsumedTokens} tokens");
            Console.WriteLine($"  创建时间: {finalGoal.CreatedAt:yyyy-MM-dd HH:mm:ss}");
            Console.WriteLine($"  更新时间: {finalGoal.UpdatedAt:yyyy-MM-dd HH:mm:ss}");
        }
    }
    else
    {
        // ═══════════════════════════════════════════════
        // 普通模式：单次 AgentRuntime 调用
        // ═══════════════════════════════════════════════
        Console.WriteLine("[普通模式] 单次执行...");
        Console.WriteLine();

        var result = await runtime.RunAsync(session, task, cts.Token,
            approvalCallback: (_, _, _) => new ValueTask<bool>(true));

        Console.WriteLine();
        Console.WriteLine("── Agent 最终输出 ────────────────────");
        Console.WriteLine(result);
    }
}
catch (OperationCanceledException)
{
    Console.WriteLine();
    Console.WriteLine("[已取消]");
}
catch (Exception ex)
{
    Console.WriteLine();
    Console.WriteLine($"[ERROR] {ex.InnerException?.Message ?? ex.Message}");
}

// ── 输出统计 ──────────────────────────────────────────
Console.WriteLine();
Console.WriteLine("── Session 统计 ──────────────────────");
Console.WriteLine($"  Input tokens:  {session.TotalInputTokens}");
Console.WriteLine($"  Output tokens: {session.TotalOutputTokens}");
Console.WriteLine($"  历史消息数:    {session.History.Count}");

// ── 进度 Hook ─────────────────────────────────────────
file sealed class GoalDemoProgressHook : IToolHook
{
    private int _step;

    public string Name => "goal_demo_progress";

    public ValueTask<HookResult> BeforeExecuteAsync(string toolName, string arguments, CancellationToken ct)
    {
        _step++;
        var shortArgs = arguments.Length > 100 ? arguments[..100] + "..." : arguments;
        Console.ForegroundColor = ConsoleColor.DarkGray;
        Console.WriteLine($"    [步骤 {_step}] {toolName}  {shortArgs}");
        Console.ResetColor();
        return new(HookResult.Allow());
    }

    public ValueTask AfterExecuteAsync(string toolName, string arguments, string result, TimeSpan duration, bool failed, CancellationToken ct)
    {
        var status = failed ? "失败" : "完成";
        var preview = result.Length > 80 ? result[..80] + "..." : result;
        Console.ForegroundColor = ConsoleColor.DarkGray;
        Console.WriteLine($"    {status} ({duration.TotalMilliseconds:F0}ms) → {preview}");
        Console.ResetColor();
        return ValueTask.CompletedTask;
    }
}
