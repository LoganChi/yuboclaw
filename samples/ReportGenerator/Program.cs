using System.ClientModel;
using System.Reflection;
using System.Text;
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
var llmModel = config["LLM:Model"]!;
var outputDir = config["Output:Directory"] ?? "./output";
var senseNovaKey = config["SenseNova:ApiKey"]
    ?? Environment.GetEnvironmentVariable("SENSENOVA_API_KEY")
    ?? "";
var searchProvider = config["WebSearch:Provider"] ?? "tavily";
var searchApiKey = config["WebSearch:ApiKey"]
    ?? Environment.GetEnvironmentVariable("TAVILY_API_KEY")
    ?? "";

Console.OutputEncoding = Encoding.UTF8;
Console.WriteLine("=== 调研报表生成器 ===");
Console.WriteLine();

// ── 创建 ChatClient ──────────────────────────────────
var openAiOptions = new OpenAIClientOptions { Endpoint = new Uri(llmEndpoint) };
var openAiClient = new OpenAIClient(new ApiKeyCredential(llmApiKey), openAiOptions);
var chatClient = openAiClient.GetChatClient(llmModel).AsIChatClient();

// ── 配置工具集 ────────────────────────────────────────
var toolingConfig = new ToolingConfig
{
    AllowedReadRoots = ["*"],
    AllowedWriteRoots = ["*"],
    AllowShell = true,
    WebFetchTimeoutSeconds = 30
};

var tools = new List<ITool>
{
    new WebFetchTool(toolingConfig),

    new WebSearchTool(new WebSearchConfig
    {
        Provider = searchProvider,
        ApiKey = searchApiKey,
        MaxResults = 5
    }),

    new ImageGenTool(new ImageGenConfig
    {
        ApiKey = senseNovaKey,
        Model = "sensenova-u1-fast",
        Size = "1024x1024",
        OutputDirectory = Path.Combine(outputDir, "images")
    }),

    new FileWriteTool(toolingConfig),
};

// ── 用户输入任务 ──────────────────────────────────────
Console.WriteLine("请描述你想生成的调研报表任务：");
Console.WriteLine("（例如：生成今日足球热点简报、分析AI行业最新动态、汇总本周科技新闻...）");
Console.WriteLine();
Console.Write("> ");
var task = Console.ReadLine()?.Trim();

if (string.IsNullOrWhiteSpace(task))
{
    Console.WriteLine("任务描述不能为空，退出。");
    return;
}

// ── 构建 System Prompt ────────────────────────────────
var today = DateTime.Now.ToString("yyyy年MM月dd日 dddd");
var outputDirSlash = outputDir.Replace("\\", "/");
var systemPrompt = $"你是调研报表分析师。今天是{today}。产出保存到 {outputDirSlash}/ 目录，文件名含日期。";

// ── 创建 AgentRuntime ─────────────────────────────────
var runtime = new AgentRuntime(
    chatClient,
    tools,
    systemPrompt,
    hooks: [],
    maxHistoryTurns: 30);

// ── 执行任务 ─────────────────────────────────────────
var sessionId = $"report-{DateTime.Now:yyyyMMdd-HHmmss}";
var session = new Session(sessionId, "user-task");

Console.WriteLine();
Console.WriteLine("正在执行任务...");
Console.WriteLine();

var result = await runtime.RunAsync(session, task, CancellationToken.None,
    approvalCallback: (_, _, _) => new ValueTask<bool>(true));

Console.WriteLine();
Console.WriteLine("=== Agent 最终输出 ===");
Console.WriteLine(result);
Console.WriteLine();
Console.WriteLine($"Token 使用: Input={session.TotalInputTokens}, Output={session.TotalOutputTokens}");
Console.WriteLine();

// 检查输出文件
if (Directory.Exists(outputDir))
{
    var mdFiles = Directory.GetFiles(outputDir, "*.md");
    if (mdFiles.Length > 0)
    {
        Console.WriteLine($"[OK] 输出文件: {mdFiles.Length} 个");
        foreach (var f in mdFiles)
        {
            var info = new FileInfo(f);
            Console.WriteLine($"     - {Path.GetFullPath(f)} ({info.Length} bytes)");
        }
    }
}

// 检查图片
var imgDir = Path.Combine(outputDir, "images");
if (Directory.Exists(imgDir))
{
    var images = Directory.GetFiles(imgDir, "img-*.png");
    if (images.Length > 0)
    {
        Console.WriteLine($"[OK] 生成图片: {images.Length} 张");
        foreach (var img in images)
            Console.WriteLine($"     - {Path.GetFullPath(img)}");
    }
}
