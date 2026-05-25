using System.ClientModel;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using OpenAI;

namespace Yubo.AI.Claw.Tests;

/// <summary>
/// 集成测试基础设施：创建 GLM IChatClient + 共享辅助类
/// </summary>
public abstract class IntegrationTestBase
{
    private static readonly Lazy<IChatClient> LazyClient = new(() =>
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
        return openAiClient.GetChatClient(model).AsIChatClient();
    });

    protected IChatClient ChatClient => LazyClient.Value;

    protected static string NormalizeForAssertion(string value) =>
        Regex.Replace(value, @"[\s\p{P}]+", string.Empty).ToUpperInvariant();

    // ── 共享测试工具 ──────────────────────────────────────────

    protected sealed class CalculatorAddTool : ITool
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

    protected sealed class RecordingGovernanceService : IToolGovernanceService
    {
        private readonly GovernanceDecision _decision;
        public RecordingGovernanceService(GovernanceDecision decision) => _decision = decision;

        public List<ToolGovernanceContext> AuthorizeCalls { get; } = [];
        public List<(ToolGovernanceContext Context, GovernanceDecision Decision, ToolGovernanceExecutionResult Result)> RecordCalls { get; } = [];

        public ValueTask<GovernanceDecision> AuthorizeAsync(ToolGovernanceContext context, CancellationToken ct)
        {
            AuthorizeCalls.Add(context);
            return new(_decision);
        }

        public ValueTask RecordResultAsync(ToolGovernanceContext context, GovernanceDecision decision,
            ToolGovernanceExecutionResult result, CancellationToken ct)
        {
            RecordCalls.Add((context, decision, result));
            return ValueTask.CompletedTask;
        }
    }

    protected sealed class RecordingToolHook : IToolHook
    {
        private readonly bool _beforeResult;
        public RecordingToolHook(bool beforeResult) => _beforeResult = beforeResult;

        public string Name => "recording";
        public List<(string ToolName, string Arguments)> BeforeCalls { get; } = [];
        public List<(string ToolName, string Arguments, string Result, TimeSpan Duration, bool Failed)> AfterCalls { get; } = [];

        public ValueTask<HookResult> BeforeExecuteAsync(string toolName, string arguments, CancellationToken ct)
        {
            BeforeCalls.Add((toolName, arguments));
            return new(_beforeResult ? HookResult.Allow() : HookResult.Deny());
        }

        public ValueTask AfterExecuteAsync(string toolName, string arguments, string result,
            TimeSpan duration, bool failed, CancellationToken ct)
        {
            AfterCalls.Add((toolName, arguments, result, duration, failed));
            return ValueTask.CompletedTask;
        }
    }
}
