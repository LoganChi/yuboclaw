using System.ClientModel;
using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using OpenAI;
using Yubo.AI.Claw;
using Yubo.AI.Claw.Web;
using Yubo.AI.Claw.Web.Endpoints;
using Yubo.AI.Claw.Web.Hooks;

var builder = WebApplication.CreateBuilder(args);

// ── CORS（桌面端跨域支持） ────────────────────────────────
builder.Services.AddCors(o => o.AddDefaultPolicy(p =>
    p.AllowAnyOrigin().AllowAnyMethod().AllowAnyHeader()));

// ── 配置 ────────────────────────────────────────────────
var config = builder.Configuration;
var llmEndpoint = config["LLM:Endpoint"] ?? throw new InvalidOperationException("Missing config: LLM:Endpoint");
var llmApiKey = config["LLM:ApiKey"] ?? throw new InvalidOperationException("Missing config: LLM:ApiKey");
var llmModel = config["LLM:Model"] ?? "glm-5.1";

// ── ChatClient ──────────────────────────────────────────
var openAiOptions = new OpenAIClientOptions { Endpoint = new Uri(llmEndpoint), NetworkTimeout = TimeSpan.FromMinutes(5) };
var chatClient = new OpenAIClient(new ApiKeyCredential(llmApiKey), openAiOptions).GetChatClient(llmModel).AsIChatClient();

// ── Memory ──────────────────────────────────────────────
var memoryConfig = new MemoryConfig
{
    Provider = config["Memory:Provider"] ?? "file",
    StoragePath = config["Memory:StoragePath"] ?? "./memory",
    ConnectionString = config["Memory:ConnectionString"]
};
var memoryStore = MemoryStoreFactory.Create(memoryConfig);

// ── Rollout（SQLite 事件日志） ──────────────────────────
var dbFactory = MemoryStoreFactory.CreateDbContextFactory(memoryConfig);
var rolloutStore = new RolloutStore(dbFactory);

// ── 初始化 SQLite Schema + WAL ──────────────────────────────
{
    await using var db = await dbFactory.CreateDbContextAsync(CancellationToken.None);
    await db.Database.EnsureCreatedAsync(CancellationToken.None);
    // 迁移：为已有数据库添加 Title 列
    try { await db.Database.ExecuteSqlRawAsync("ALTER TABLE Sessions ADD COLUMN Title TEXT NOT NULL DEFAULT ''", CancellationToken.None); } catch { /* 列已存在，忽略 */ }
    await db.EnableWalModeAsync(CancellationToken.None);
}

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

// ── 工具注册 ─────────────────────────────────────────────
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
};

if (toolingConfig.AllowShell)
{
    tools.Add(new ShellTool(toolingConfig));
    tools.Add(new ProcessTool(new ProcessManager(), toolingConfig, taskRegistry));
}

if (toolingConfig.AllowedWriteRoots is { Length: > 0 })
    tools.Add(new FileWriteTool(toolingConfig));

// FeishuCli（可选）
if (bool.TryParse(config["FeishuCli:Enabled"], out var efc) && efc)
    tools.Add(new FeishuCliTool());

// ImageGen（可选）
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

// WebSearch（可选）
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

// ── Skills + Prompt Modules ─────────────────────────────
var skillsDir = config["Skills:Directory"] ?? "../Yubo.AI.Claw/Skills";
var skills = SkillLoader.LoadFromDirectory(skillsDir);
var promptsDir = config["Prompts:Directory"] ?? "../Yubo.AI.Claw/Prompts";
var promptModules = SkillPromptBuilder.LoadPromptModules(promptsDir);
var systemPrompt = config["SystemPrompt"] ?? "你是一个有用的AI助手。";
var enrichedPrompt = SkillPromptBuilder.BuildPrompt(systemPrompt, promptModules, skills);

// ── Hooks ────────────────────────────────────────────────
var progressHook = new ConsoleProgressHook();
Func<string, string, CancellationToken, ValueTask>? onDocCreated = null;
progressHook.OnDocCreated = (docId, docTitle, ct) =>
    onDocCreated?.Invoke(docId, docTitle, ct) ?? ValueTask.CompletedTask;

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

// ── Session 管理器 + Rollout ────────────────────────────
var sessionManager = new SessionManager(memoryStore, rolloutStore);
var chatLocks = new ConcurrentDictionary<string, SemaphoreSlim>();

// ── Build ───────────────────────────────────────────────
var app = builder.Build();
app.UseCors();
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

// ── 注册端点 ────────────────────────────────────────────
if (feishuChannel is not null)
    app.MapFeishuWebhook(feishuChannel, runtime, sessionManager, rolloutStore, chatLocks, onDocCreated);

app.MapChatStream(runtime, turnEngine, goalStore, sessionManager, rolloutStore);
app.MapSessionApi(sessionManager, tools, goalStore);
app.MapGoalApi(goalStore);

// ── 应用关闭时清理 Rollout Writers ──────────────────────────
app.Lifetime.ApplicationStopping.Register(async () => await rolloutStore.CloseAllAsync());

// ── Skill + Prompt 热重载 ─────────────────────────────────
if (bool.TryParse(config["Skills:Watch"], out var sw) && sw)
{
    var skillWatcher = new SkillWatcher(skillsDir, promptsDir, () =>
    {
        var reloaded = SkillLoader.LoadFromDirectory(skillsDir);
        var reloadedModules = SkillPromptBuilder.LoadPromptModules(promptsDir);
        var newPrompt = SkillPromptBuilder.BuildPrompt(systemPrompt, reloadedModules, reloaded);
        runtime.UpdateSystemPrompt(newPrompt);
        return reloaded;
    });
    skillWatcher.Start();
    app.Lifetime.ApplicationStopping.Register(() => skillWatcher.Dispose());
}

// ── SPA fallback ────────────────────────────────────────
app.MapFallbackToFile("index.html");

// ── 端口：支持 --port=N 命令行参数 ──────────────────────
var portArg = args.FirstOrDefault(a => a.StartsWith("--port="))?[7..];
app.Run($"http://127.0.0.1:{portArg ?? config["Port"] ?? "15731"}");
