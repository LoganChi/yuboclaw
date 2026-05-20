namespace Yubo.AI.Claw.Tests;

public class SystemPromptTests : IntegrationTestBase
{
    [Fact]
    public async Task RunAsync_WithSystemPrompt_FollowsRoleConstraint()
    {
        const string systemPrompt =
            "You are a math teacher. You must answer in English only. " +
            "When asked about arithmetic, give a direct numeric answer.";

        var session = new Session("test", "user-1");
        var runtime = new AgentRuntime(ChatClient, systemPrompt: systemPrompt);

        var result = await runtime.RunAsync(
            session,
            "What is 1 + 1?",
            TestContext.Current.CancellationToken);

        Assert.False(string.IsNullOrWhiteSpace(result));
        Assert.Contains("2", result);
        Assert.All(session.History, turn => Assert.NotEqual("system", turn.Role));
        Assert.Equal(2, session.History.Count);
    }

    [Fact]
    public async Task RunAsync_SystemPromptPersistAcrossTurns()
    {
        const string systemPrompt =
            "You must always mention the word banana somewhere in your response.";

        var session = new Session("test", "user-1");
        var runtime = new AgentRuntime(ChatClient, systemPrompt: systemPrompt);
        var ct = TestContext.Current.CancellationToken;

        var r1 = await runtime.RunAsync(session, "Hello, how are you?", ct);
        var r2 = await runtime.RunAsync(session, "Tell me a joke.", ct);

        Assert.Contains("BANANA", NormalizeForAssertion(r1));
        Assert.Contains("BANANA", NormalizeForAssertion(r2));
        Assert.Equal(4, session.History.Count);
    }
}
