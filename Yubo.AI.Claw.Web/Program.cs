using System.ClientModel;
using System.ClientModel.Primitives;
using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using OpenAI;
using Yubo.AI.Claw;
using Yubo.AI.Claw.Web;
using Yubo.AI.Claw.Web.Endpoints;
using Yubo.AI.Claw.Web.Hooks;
using Yubo.AI.Claw.Web.Scheduling;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddCors(o => o.AddDefaultPolicy(p =>
    p.AllowAnyOrigin().AllowAnyMethod().AllowAnyHeader()));

var config = builder.Configuration;
var llmEndpoint = config["LLM:Endpoint"] ?? throw new InvalidOperationException("Missing config: LLM:Endpoint");
var llmApiKey = config["LLM:ApiKey"] ?? throw new InvalidOperationException("Missing config: LLM:ApiKey");
var llmModel = config["LLM:Model"] ?? "glm-5.1";

var openAiOptions = new OpenAIClientOptions
{
    Endpoint = new Uri(llmEndpoint),
    // NetworkTimeout: 单次 HTTP 调用上限。
    // Phase 2 撰写报告正文（1500-3000 字）在 GLM-5.1 长 context 下需要 2-3 分钟，
    // 设短了（如 90s）会让正常长任务直接超时失败。
    // 5 分钟是兜底（防止真的 hang 死），由上层 BuildNaturalLanguageSummaryAsync 等加更短超时。
    NetworkTimeout = TimeSpan.FromMinutes(5),
    // 禁用 SDK 内置重试：默认 maxRetries=4，超时会重试 4 次（总耗时 4×5min=20min），
    // 用户等不起。超时和 429 由 AgentRuntime 的 IsTransientLlmError 自己处理（指数退避）。
    RetryPolicy = new ClientRetryPolicy(maxRetries: 0)
};
var chatClient = new OpenAIClient(new ApiKeyCredential(llmApiKey), openAiOptions)
    .GetChatClient(llmModel)
    .AsIChatClient();

var memoryConfig = new MemoryConfig
{
    Provider = config["Memory:Provider"] ?? "file",
    StoragePath = config["Memory:StoragePath"] ?? "./memory",
    ConnectionString = config["Memory:ConnectionString"]
};
var memoryStore = MemoryStoreFactory.Create(memoryConfig);
var dbFactory = MemoryStoreFactory.CreateDbContextFactory(memoryConfig);
var rolloutStore = new RolloutStore(dbFactory);

{
    await using var db = await dbFactory.CreateDbContextAsync(CancellationToken.None);
    await db.Database.EnsureCreatedAsync(CancellationToken.None);
    try
    {
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE Sessions ADD COLUMN Title TEXT NOT NULL DEFAULT ''",
            CancellationToken.None);
    }
    catch
    {
        // column already exists
    }

    try
    {
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE Sessions ADD COLUMN PromptProfileId TEXT NOT NULL DEFAULT ''",
            CancellationToken.None);
    }
    catch
    {
        // column already exists
    }

    try
    {
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE Sessions ADD COLUMN SessionPromptNote TEXT NOT NULL DEFAULT ''",
            CancellationToken.None);
    }
    catch
    {
        // column already exists
    }

    try
    {
        await db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE Sessions ADD COLUMN LastActivityTime INTEGER NOT NULL DEFAULT 0",
            CancellationToken.None);
        // 回填：用 UpdatedAt 作为旧会话的最后活动时间
        await db.Database.ExecuteSqlRawAsync(
            "UPDATE Sessions SET LastActivityTime = UpdatedAt WHERE LastActivityTime = 0",
            CancellationToken.None);
    }
    catch
    {
        // column already exists
    }

    await db.EnableWalModeAsync(CancellationToken.None);
}

var toolingConfig = new ToolingConfig
{
    AllowedReadRoots = config.GetSection("Tools:AllowedReadRoots").Get<string[]>() ?? ["*"],
    AllowedWriteRoots = config.GetSection("Tools:AllowedWriteRoots").Get<string[]>() ?? [],
    AllowShell = bool.TryParse(config["Tools:AllowShell"], out var allowShell) && allowShell,
    WebFetchTimeoutSeconds = int.TryParse(config["Tools:WebFetchTimeoutSeconds"], out var webFetchTimeout) ? webFetchTimeout : 30
};

var taskRegistry = new TaskRegistry();
var scheduledTaskStore = new ScheduledTaskStore(memoryStore);
var goalConfig = new GoalConfig
{
    MaxTurns = int.TryParse(config["Goal:MaxTurns"], out var maxTurns) ? maxTurns : 100,
    DefaultBudgetTokens = int.TryParse(config["Goal:DefaultBudgetTokens"], out var defaultBudget) ? defaultBudget : null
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
    new CreateGoalTool(goalStore, goalConfig),
    new GetGoalTool(goalStore),
    new UpdateGoalTool(goalStore, goalConfig),
    new ScheduleTaskTool(scheduledTaskStore, taskRegistry),
};

var mcpServers = config.GetSection("McpServers").Get<Dictionary<string, McpServerConfig>>()
    ?? new Dictionary<string, McpServerConfig>(StringComparer.Ordinal);

if (mcpServers.Count > 0)
    tools.Add(new McpNativeTool(mcpServers));

if (toolingConfig.AllowShell)
{
    tools.Add(new ShellTool(toolingConfig));
    tools.Add(new ProcessTool(new ProcessManager(), toolingConfig, taskRegistry));
}

if (toolingConfig.AllowedWriteRoots is { Length: > 0 })
    tools.Add(new FileWriteTool(toolingConfig));

if (bool.TryParse(config["FeishuCli:Enabled"], out var feishuCliEnabled) && feishuCliEnabled)
    tools.Add(new FeishuCliTool());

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

var videoGenKey = config["VideoGen:ApiKey"] ?? Environment.GetEnvironmentVariable("AGNES_API_KEY") ?? "";
if (!string.IsNullOrEmpty(videoGenKey))
{
    tools.Add(new VideoGenTool(new VideoGenConfig
    {
        ApiKey = videoGenKey,
        Model = config["VideoGen:Model"] ?? "agnes-video-v2.0",
        Width = int.TryParse(config["VideoGen:Width"], out var vw) ? vw : 1152,
        Height = int.TryParse(config["VideoGen:Height"], out var vh) ? vh : 768,
        NumFrames = int.TryParse(config["VideoGen:NumFrames"], out var nf) ? nf : 121,
        FrameRate = int.TryParse(config["VideoGen:FrameRate"], out var fr) ? fr : 24,
        SyncWaitSeconds = int.TryParse(config["VideoGen:SyncWaitSeconds"], out var sw) ? sw : 90,
        PollIntervalSeconds = int.TryParse(config["VideoGen:PollIntervalSeconds"], out var pi) ? pi : 8,
        OutputDirectory = Path.Combine(Path.GetTempPath(), "yubo-claw-videos")
    }, taskRegistry));
}

// WebSearch key 解析优先级：
//   1) WebSearch:ApiKeys（数组，推荐，支持多 key 轮询）
//   2) WebSearch:ApiKey（单值，向后兼容）
//   3) TAVILY_API_KEYS 环境变量（逗号分隔，部署场景）
//   4) TAVILY_API_KEY 环境变量（单值，向后兼容）
var searchApiKeys = config.GetSection("WebSearch:ApiKeys").Get<string[]>() ?? Array.Empty<string>();
var searchSingleKey = config["WebSearch:ApiKey"] ?? Environment.GetEnvironmentVariable("TAVILY_API_KEY") ?? "";
var searchEnvMulti = Environment.GetEnvironmentVariable("TAVILY_API_KEYS") ?? "";

var searchKeyList = new List<string>(searchApiKeys.Where(k => !string.IsNullOrWhiteSpace(k)));
if (!string.IsNullOrWhiteSpace(searchSingleKey) && !searchKeyList.Contains(searchSingleKey))
    searchKeyList.Add(searchSingleKey);
foreach (var k in searchEnvMulti.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
{
    if (!searchKeyList.Contains(k))
        searchKeyList.Add(k);
}

if (searchKeyList.Count > 0)
{
    tools.Add(new WebSearchTool(new WebSearchConfig
    {
        Provider = config["WebSearch:Provider"] ?? "tavily",
        ApiKey = searchSingleKey,
        ApiKeys = searchKeyList,
        KeyCooldownSeconds = int.TryParse(config["WebSearch:KeyCooldownSeconds"], out var kcs) ? kcs : 60,
        MaxResults = 5
    }));
}

var skillsDir = config["Skills:Directory"] ?? "../Yubo.AI.Claw/Skills";
List<SkillDefinition> skills = SkillLoader.LoadFromDirectory(skillsDir);
var promptsDir = config["Prompts:Directory"] ?? "../Yubo.AI.Claw/Prompts";
List<PromptModuleDefinition> promptModules = SkillPromptBuilder.LoadPromptModuleDefinitions(promptsDir);
var systemPrompt = config["SystemPrompt"] ?? "你是一个有用的AI助手。";
var staticMcpToolCatalog = McpToolCatalog.FromConfiguration(config);
var dynamicMcpToolCatalog = await McpToolCatalogPersistence.LoadAsync(memoryStore, CancellationToken.None);
var mcpToolCatalog = dynamicMcpToolCatalog.Merge(staticMcpToolCatalog);
CapabilityCatalog capabilityCatalog = CapabilityCatalog.Create(skills, promptModules, tools, mcpToolCatalog);

Func<string, string, CancellationToken, ValueTask>? onDocCreated = null;
Func<IReadOnlyList<IToolHook>> hookFactory = () =>
{
    var hook = new ConsoleProgressHook();
    hook.OnDocCreated = (docId, docTitle, ct) =>
        onDocCreated?.Invoke(docId, docTitle, ct) ?? ValueTask.CompletedTask;
    return [hook];
};

var compactionPolicy = new CompactionPolicy
{
    TriggerTokenThreshold = int.TryParse(config["Compaction:TriggerTokenThreshold"], out var threshold) ? threshold : 200_000,
    Enabled = !bool.TryParse(config["Compaction:Enabled"], out var compactionEnabled) || compactionEnabled
};

var turnContextAssembler = new TurnContextAssembler(
    new SkillSelector(),
    new ToolSelector(),
    new McpSelector(),
    new ContextBudgetManager());

var promptManagementService = new PromptManagementService(
    memoryStore,
    () => systemPrompt,
    () => promptModules,
    () => skills,
    () => tools,
    () => staticMcpToolCatalog,
    () => capabilityCatalog,
    turnContextAssembler);

var runtimeFactory = new TurnContextRuntimeFactory(
    chatClient,
    () => systemPrompt,
    () => promptModules,
    () => skills,
    () => tools,
    () => capabilityCatalog,
    hookFactory,
    goalStore,
    goalConfig,
    promptManagementService,
    turnContextAssembler,
    compactionPolicy,
    maxHistoryTurns: 30,
    maxIterations: 80);

var reportOrchestrator = new ReportOrchestrator(
    chatClient,
    tools,
    skills,
    systemPrompt,
    compactionPolicy,
    maxHistoryTurns: 30);

var activeTaskTracker = new ActiveTaskTracker();
builder.Services.AddSingleton<IActiveTaskTracker>(_ => activeTaskTracker);

var pptOrchestrator = new PptOrchestrator(
    chatClient,
    tools,
    skills,
    systemPrompt,
    compactionPolicy,
    maxHistoryTurns: 30,
    taskTracker: activeTaskTracker);

var sessionManager = new SessionManager(memoryStore, rolloutStore);
var chatLocks = new ConcurrentDictionary<string, SemaphoreSlim>();

// 定时任务调度 — DI 注册（必须在 Build 之前）
FeishuCliTool? feishuCliTool = tools.OfType<FeishuCliTool>().FirstOrDefault();
var schedulingEnabled = !bool.TryParse(config["Scheduling:Enabled"], out var se) || se;
var maxConcurrentTasks = int.TryParse(config["Scheduling:MaxConcurrentTasks"], out var mct) ? mct : 3;
var pollIntervalSeconds = int.TryParse(config["Scheduling:PollIntervalSeconds"], out var pis) ? pis : 10;

// 替换 ScheduleTaskTool 为带 FeishuCliTool 的版本（在 tools 列表构建之后）
var idx = tools.FindIndex(t => t.Name == "manage_scheduled_task");
if (idx >= 0)
    tools[idx] = new ScheduleTaskTool(scheduledTaskStore, taskRegistry, feishuCliTool);

SchedulerService? schedulerService = null;
if (schedulingEnabled)
{
    schedulerService = new SchedulerService(
        scheduledTaskStore, sessionManager, runtimeFactory,
        feishuCliTool, taskRegistry, maxConcurrentTasks, pollIntervalSeconds);
    builder.Services.AddSingleton<SchedulerService>(_ => schedulerService);
    builder.Services.AddHostedService(sp => sp.GetRequiredService<SchedulerService>());
}

// 睡眠整理 — DI 注册（必须在 Build 之前）
var organizerEnabled = !bool.TryParse(config["SleepOrganizer:Enabled"], out var orgE) || orgE;
SleepOrganizerService? organizerService = null;
if (organizerEnabled)
{
    var organizerConfig = new SleepOrganizerConfig
    {
        IdleThresholdMinutes = int.TryParse(config["SleepOrganizer:IdleThresholdMinutes"], out var itm) ? itm : 30,
        PollIntervalSeconds = int.TryParse(config["SleepOrganizer:PollIntervalSeconds"], out var oPis) ? oPis : 120,
        MaxConcurrentOrganizing = int.TryParse(config["SleepOrganizer:MaxConcurrentOrganizing"], out var mco) ? mco : 2,
        MaxSessionsPerRun = int.TryParse(config["SleepOrganizer:MaxSessionsPerRun"], out var mspr) ? mspr : 10,
        MinSessionTurns = int.TryParse(config["SleepOrganizer:MinSessionTurns"], out var mst) ? mst : 6,
    };
    organizerService = new SleepOrganizerService(
        sessionManager, memoryStore, chatClient, rolloutStore, organizerConfig, activeTaskTracker);
    builder.Services.AddSingleton<SleepOrganizerService>(_ => organizerService);
    builder.Services.AddHostedService(sp => sp.GetRequiredService<SleepOrganizerService>());
}

var app = builder.Build();
app.UseCors();
app.UseStaticFiles();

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

if (feishuChannel is not null)
    app.MapFeishuWebhook(feishuChannel, runtimeFactory, sessionManager, rolloutStore, chatLocks, onDocCreated, reportOrchestrator, pptOrchestrator);

app.MapChatStream(runtimeFactory, goalStore, sessionManager, rolloutStore);
app.MapSessionApi(sessionManager, tools, goalStore);
app.MapGoalApi(goalStore);

// 定时任务调度 — Build 后绑定（DI 注册已移至 Build 前）
if (schedulingEnabled && schedulerService is not null)
{
    app.MapScheduledTaskApi(scheduledTaskStore, schedulerService);
    app.Lifetime.ApplicationStopping.Register(() => schedulerService.Dispose());
}

// 睡眠整理 — Build 后绑定（DI 注册已移至 Build 前）
if (organizerEnabled && organizerService is not null)
{
    app.Lifetime.ApplicationStopping.Register(() => organizerService.Dispose());
}

Func<CancellationToken, ValueTask> reloadPromptAssets = async ct =>
{
    skills = SkillLoader.LoadFromDirectory(skillsDir);
    promptModules = SkillPromptBuilder.LoadPromptModuleDefinitions(promptsDir);
    dynamicMcpToolCatalog = await McpToolCatalogPersistence.LoadAsync(memoryStore, ct);
    mcpToolCatalog = dynamicMcpToolCatalog.Merge(staticMcpToolCatalog);
    capabilityCatalog = CapabilityCatalog.Create(skills, promptModules, tools, mcpToolCatalog);
};
app.MapPromptManagementApi(promptManagementService, sessionManager, goalStore, reloadPromptAssets);
app.MapSkillStoreApi(skillsDir, reloadPromptAssets);

app.Lifetime.ApplicationStopping.Register(async () => await rolloutStore.CloseAllAsync());

if (bool.TryParse(config["Skills:Watch"], out var watchSkills) && watchSkills)
{
    var skillWatcher = new SkillWatcher(skillsDir, promptsDir, () =>
    {
        reloadPromptAssets(CancellationToken.None).GetAwaiter().GetResult();
        return skills;
    });

    skillWatcher.Start();
    app.Lifetime.ApplicationStopping.Register(() => skillWatcher.Dispose());
}

app.MapFallbackToFile("index.html");

var portArg = args.FirstOrDefault(a => a.StartsWith("--port="))?[7..];
app.Run($"http://127.0.0.1:{portArg ?? config["Port"] ?? "15731"}");

