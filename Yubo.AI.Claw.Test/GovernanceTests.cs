namespace Yubo.AI.Claw.Tests;

public class GovernanceTests : IntegrationTestBase
{
    [Fact]
    public async Task RunAsync_RealLLM_GovernanceBlock_PreventsToolExecution()
    {
        var governance = new RecordingGovernanceService(new GovernanceDecision
        {
            Action = GovernanceAction.Block,
            Reason = "blocked by test policy"
        });
        var addTool = new CalculatorAddTool();
        var session = new Session("test", "user-1");
        var runtime = new AgentRuntime(
            ChatClient,
            [addTool],
            "You must use the calculator_add tool before replying. If the tool is blocked, explain that briefly in English.",
            [],
            governance);

        var result = await runtime.RunAsync(
            session,
            "Use calculator_add to add 7 and 9, then report the outcome.",
            TestContext.Current.CancellationToken);

        Assert.False(string.IsNullOrWhiteSpace(result));
        Assert.Equal(0, addTool.CallCount);
        Assert.Single(governance.AuthorizeCalls);
        Assert.Single(governance.RecordCalls);
        Assert.False(governance.RecordCalls[0].Result.Succeeded);
    }
}
