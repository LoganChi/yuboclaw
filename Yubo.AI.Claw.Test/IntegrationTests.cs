using System.ClientModel;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using OpenAI;

namespace Yubo.AI.Claw.Tests;

public class IntegrationTests
{
    private readonly IChatClient _chatClient;

    public IntegrationTests()
    {
        var config = new ConfigurationBuilder()
            .SetBasePath(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location)!)
            .AddJsonFile("appsettings.json")
            .Build();

        var endpoint = config["LLM:Endpoint"]!;
        var apiKey = config["LLM:ApiKey"]!;
        var model = config["LLM:Model"]!;

        var options = new OpenAIClientOptions { Endpoint = new Uri(endpoint) };
        var openAiClient = new OpenAIClient(new ApiKeyCredential(apiKey), options);
        var chatClient = openAiClient.GetChatClient(model);
        _chatClient = chatClient.AsIChatClient();
    }

    [Fact]
    public async Task RunAsync_RealLLM_SimpleConversation()
    {
        var runtime = new AgentRuntime(_chatClient);
        var session = new Session("test", "user-1");

        var result = await runtime.RunAsync(session, "请用一句话回答，1+1等于几？", CancellationToken.None);

        Assert.False(string.IsNullOrWhiteSpace(result));
        Assert.Contains("2", result);
        Assert.Equal(2, session.History.Count);
        Assert.Equal("user", session.History[0].Role);
        Assert.Equal("assistant", session.History[1].Role);
        Assert.True(session.TotalInputTokens > 0);
        Assert.True(session.TotalOutputTokens > 0);
    }

    [Fact]
    public async Task RunAsync_RealLLM_MultiTurnConversation()
    {
        var runtime = new AgentRuntime(_chatClient);
        var session = new Session("test", "user-1");

        var r1 = await runtime.RunAsync(session, "我的名字是小明，请记住。只回答'好的'。", CancellationToken.None);
        Assert.False(string.IsNullOrWhiteSpace(r1));

        var r2 = await runtime.RunAsync(session, "我叫什么名字？只回答名字。", CancellationToken.None);
        Assert.False(string.IsNullOrWhiteSpace(r2));
        Assert.Contains("小明", r2);

        Assert.Equal(4, session.History.Count);
    }

    [Fact]
    public async Task RunAsync_RealLLM_ToolCalling()
    {
        var addTool = new CalculatorAddTool();
        var runtime = new AgentRuntime(_chatClient, [addTool]);
        var session = new Session("test", "user-1");

        var result = await runtime.RunAsync(
            session,
            "请用 calculator_add 工具计算 15 + 27，然后告诉我结果。",
            CancellationToken.None);

        Assert.False(string.IsNullOrWhiteSpace(result));
        Assert.Contains("42", result);
        Assert.Equal(1, addTool.CallCount);
    }

    [Fact]
    public async Task RunAsync_WithSystemPrompt_FollowsRoleConstraint()
    {
        const string systemPrompt =
            "You must answer in English only. " +
            "For arithmetic questions, answer exactly: The answer is 2.";

        var runtime = new AgentRuntime(_chatClient, systemPrompt: systemPrompt);
        var session = new Session("test", "user-1");

        var result = await runtime.RunAsync(session, "请根据你的规则回答：1+1等于几？", CancellationToken.None);

        Assert.False(string.IsNullOrWhiteSpace(result));
        Assert.Equal("THEANSWERIS2", NormalizeForAssertion(result));
        Assert.DoesNotContain(result, IsChineseCharacter);
        Assert.Equal(2, session.History.Count);
    }

    [Fact]
    public async Task RunAsync_SystemPromptPersistAcrossTurns()
    {
        const string systemPrompt = "You must always answer with exactly the uppercase English word APPLE.";

        var runtime = new AgentRuntime(_chatClient, systemPrompt: systemPrompt);
        var session = new Session("test", "user-1");

        var r1 = await runtime.RunAsync(session, "你好", CancellationToken.None);
        var r2 = await runtime.RunAsync(session, "再说一次", CancellationToken.None);

        Assert.Equal("APPLE", NormalizeForAssertion(r1));
        Assert.Equal("APPLE", NormalizeForAssertion(r2));
        Assert.Equal(4, session.History.Count);
    }

    private static string NormalizeForAssertion(string value)
    {
        return Regex.Replace(value, @"[\s\p{P}]+", string.Empty).ToUpperInvariant();
    }

    private static bool IsChineseCharacter(char c)
    {
        return c >= '\u4e00' && c <= '\u9fff';
    }

    private sealed class CalculatorAddTool : ITool
    {
        public int CallCount { get; private set; }

        public string Name => "calculator_add";
        public string Description => "Compute the sum of two numbers.";
        public string ParameterSchema => """{"type":"object","properties":{"a":{"type":"number"},"b":{"type":"number"}},"required":["a","b"]}""";

        public ValueTask<string> ExecuteAsync(string argumentsJson, CancellationToken ct)
        {
            CallCount++;
            var doc = JsonDocument.Parse(argumentsJson);
            var a = doc.RootElement.GetProperty("a").GetDouble();
            var b = doc.RootElement.GetProperty("b").GetDouble();
            return new($"{a + b}");
        }
    }
}
