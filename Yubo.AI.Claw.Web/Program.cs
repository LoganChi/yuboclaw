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
var openAiOptions = new OpenAIClientOptions { Endpoint = new Uri(llmEndpoint) };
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

var tools = new List<ITool>
{
    new FileReadTool(toolingConfig),
    new WebFetchTool(toolingConfig),
    new MemoryNoteTool(memoryStore),
    new MemorySearchTool(memoryStore),
};

if (toolingConfig.AllowShell)
    tools.Add(new ShellTool(toolingConfig));

if (toolingConfig.AllowedWriteRoots is { Length: > 0 })
    tools.Add(new FileWriteTool(toolingConfig));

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

// ── AgentRuntime ────────────────────────────────────────
var runtime = new AgentRuntime(chatClient, tools, enrichedPrompt, [], maxHistoryTurns: 30);

// ── Session 存储 ────────────────────────────────────────
var sessions = new ConcurrentDictionary<string, Session>();

// ── JSON 序列化选项（大小写不敏感） ─────────────────────
var JsonOptions = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };

var app = builder.Build();

app.UseStaticFiles();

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
        await foreach (var evt in runtime.RunStreamingAsync(
            session, req.Message, cts.Token,
            approvalCallback: (_, _, _) => new ValueTask<bool>(true)))
        {
            var json = JsonSerializer.Serialize(evt);
            await ctx.Response.WriteAsync($"data: {json}\n\n", cts.Token);
            await ctx.Response.Body.FlushAsync(cts.Token);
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

// ── SPA fallback ────────────────────────────────────────
app.MapFallbackToFile("index.html");

app.Run($"http://0.0.0.0:{config["Port"] ?? "5000"}");

record ChatRequest(string? Message, string? SessionId);
