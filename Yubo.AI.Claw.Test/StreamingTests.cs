namespace Yubo.AI.Claw.Tests;

public class StreamingTests : IntegrationTestBase
{
    [Fact]
    public async Task RunStreamingAsync_RealLLM_ReturnsTextDeltaAndComplete()
    {
        var session = new Session("test", "user-1");
        var runtime = new AgentRuntime(ChatClient);
        var ct = TestContext.Current.CancellationToken;

        var events = await runtime.RunStreamingAsync(
            session, "Say hello in English.", ct).ToListAsync(ct);

        var textDeltas = events.Where(e => e.Type == "text_delta").ToList();
        var combinedText = string.Concat(textDeltas.Select(e => e.Text));

        Assert.True(textDeltas.Count >= 1, "Should receive at least one text_delta event");
        Assert.Equal("complete", events[^1].Type);
        Assert.False(string.IsNullOrWhiteSpace(combinedText));
        Assert.Equal(2, session.History.Count);
        Assert.Equal("user", session.History[0].Role);
        Assert.Equal("assistant", session.History[1].Role);
    }
}
