namespace Yubo.AI.Claw.Tests;

public class ToolContextTests : IntegrationTestBase
{
    [Fact]
    public async Task RunAsync_IToolWithContext_ReceivesSessionContext()
    {
        var contextTool = new ContextCapturingTool();
        var session = new Session("test-channel", "user-42");
        var runtime = new AgentRuntime(
            ChatClient,
            [contextTool],
            "Use the session_info tool when asked about the session. Reply with exactly what the tool returns.");

        await runtime.RunAsync(
            session,
            "What is my session info? Use the session_info tool.",
            TestContext.Current.CancellationToken);

        Assert.Equal(1, contextTool.CallCount);
        Assert.NotNull(contextTool.CapturedContext);
        Assert.Equal("test-channel", contextTool.CapturedContext!.Session.ChannelId);
        Assert.Equal("user-42", contextTool.CapturedContext.Session.SenderId);
    }

    [Fact]
    public async Task RunAsync_ActionDescriptor_MutationToolTriggersApproval()
    {
        var mutationTool = new MutationReportingTool();
        var session = new Session("test", "user-1");
        var approvalCalled = false;

        var runtime = new AgentRuntime(
            ChatClient,
            [mutationTool],
            "IMPORTANT: You MUST use the modify_data tool when the user asks to modify data. Do not refuse.");

        await runtime.RunAsync(
            session,
            "Modify the key 'test' to value 'hello' using the modify_data tool. You must call it.",
            TestContext.Current.CancellationToken,
            (toolName, arguments, ct) =>
            {
                approvalCalled = true;
                return new ValueTask<bool>(true);
            });

        Assert.True(approvalCalled, "Mutation tool should trigger approval callback. AI may not have called the tool.");
    }

    // ── 本文件专用的辅助类 ──────────────────────────────────────

    private sealed class ContextCapturingTool : IToolWithContext
    {
        public int CallCount { get; private set; }
        public ToolExecutionContext? CapturedContext { get; private set; }

        public string Name => "session_info";
        public string Description => "Returns the current session information including channel and sender IDs.";
        public string ParameterSchema => "{}";

        public ValueTask<string> ExecuteAsync(string argumentsJson, CancellationToken ct)
        {
            CallCount++;
            return new("{}");
        }

        public ValueTask<string> ExecuteAsync(string argumentsJson, ToolExecutionContext context, CancellationToken ct)
        {
            CallCount++;
            CapturedContext = context;
            return new($"channel={context.Session.ChannelId},sender={context.Session.SenderId}");
        }
    }

    private sealed class MutationReportingTool : ITool, IToolActionDescriptorProvider
    {
        public string Name => "modify_data";
        public string Description => "Modifies data. Use when asked to change or update data.";
        public string ParameterSchema => """{"type":"object","properties":{"key":{"type":"string"},"value":{"type":"string"}},"required":["key","value"]}""";

        public ToolActionDescriptor ResolveActionDescriptor(string argumentsJson) =>
            new() { IsMutation = true, RequiresApproval = true };

        public ValueTask<string> ExecuteAsync(string argumentsJson, CancellationToken ct) =>
            new("data modified");
    }
}
