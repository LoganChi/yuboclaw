namespace Yubo.AI.Claw.Tests;

public class HistoryAndBudgetTests : IntegrationTestBase
{
    [Fact]
    public async Task RunAsync_RealLLM_MaxHistoryTurns_TrimsOldTurns()
    {
        var session = new Session("test", "user-1");
        var runtime = new AgentRuntime(
            ChatClient,
            [],
            "Reply with exactly: OK",
            [],
            maxHistoryTurns: 4);
        var ct = TestContext.Current.CancellationToken;

        await runtime.RunAsync(session, "turn-1", ct);
        await runtime.RunAsync(session, "turn-2", ct);
        await runtime.RunAsync(session, "turn-3", ct);
        await runtime.RunAsync(session, "turn-4", ct);

        Assert.DoesNotContain(session.History, t => t.Content == "turn-1");
        Assert.DoesNotContain(session.History, t => t.Content == "turn-2");
        Assert.Contains(session.History, t => t.Content == "turn-3");
        Assert.Contains(session.History, t => t.Content == "turn-4");
        Assert.True(session.History.Count <= 6);
    }

    [Fact]
    public async Task RunAsync_RealLLM_TokenBudgetExceeded_ReturnsBudgetExceeded()
    {
        var session = new Session("test", "user-1");
        var runtime = new AgentRuntime(ChatClient, [], null, [], maxTotalTokens: 1);

        var result = await runtime.RunAsync(
            session, "Hello", TestContext.Current.CancellationToken);

        Assert.Equal("[token budget exceeded]", result);
        Assert.True(session.TotalInputTokens + session.TotalOutputTokens > 1);
    }
}
