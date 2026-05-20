namespace Yubo.AI.Claw.Tests;

public class BasicConversationTests : IntegrationTestBase
{
    [Fact]
    public async Task RunAsync_RealLLM_SimpleConversation()
    {
        var session = new Session("test", "user-1");
        var runtime = new AgentRuntime(ChatClient);

        var result = await runtime.RunAsync(
            session,
            "Answer in one short sentence: what is 1 + 1?",
            TestContext.Current.CancellationToken);

        Assert.False(string.IsNullOrWhiteSpace(result));
        Assert.Contains("2", result);
        Assert.Equal(2, session.History.Count);
        Assert.Equal("user", session.History[0].Role);
        Assert.Equal("assistant", session.History[1].Role);
        Assert.True(session.TotalInputTokens > 0);
        Assert.True(session.TotalOutputTokens > 0);
    }

    [Fact]
    public async Task RunAsync_RealLLM_ToolCalling()
    {
        var addTool = new CalculatorAddTool();
        var session = new Session("test", "user-1");
        var runtime = new AgentRuntime(ChatClient, [addTool]);

        var result = await runtime.RunAsync(
            session,
            "Use the calculator_add tool to calculate 15 + 27, then tell me the result.",
            TestContext.Current.CancellationToken);

        Assert.False(string.IsNullOrWhiteSpace(result));
        Assert.Contains("42", result);
        Assert.Equal(1, addTool.CallCount);
    }

    [Fact]
    public async Task RunAsync_RealLLM_MultiTurnConversation()
    {
        var session = new Session("test", "user-1");
        var runtime = new AgentRuntime(ChatClient);
        var ct = TestContext.Current.CancellationToken;

        var r1 = await runtime.RunAsync(
            session,
            "My name is Xiao Ming. Remember it and reply with exactly: OK.",
            ct);
        var r2 = await runtime.RunAsync(
            session,
            "What is my name? Reply with the name only.",
            ct);

        Assert.False(string.IsNullOrWhiteSpace(r1));
        Assert.False(string.IsNullOrWhiteSpace(r2));
        Assert.Contains("XIAOMING", NormalizeForAssertion(r2));
        Assert.Equal(4, session.History.Count);
    }
}
