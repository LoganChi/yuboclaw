namespace Yubo.AI.Claw.Tests;

public class ToolHookTests : IntegrationTestBase
{
    [Fact]
    public async Task RunAsync_RealLLM_ToolHookBlocksExecution()
    {
        var blockingHook = new RecordingToolHook(beforeResult: false);
        var addTool = new CalculatorAddTool();
        var session = new Session("test", "user-1");
        var runtime = new AgentRuntime(
            ChatClient,
            [addTool],
            "You must use the calculator_add tool before replying. If the tool is blocked, explain that briefly in English.",
            [blockingHook]);

        var result = await runtime.RunAsync(
            session,
            "Use calculator_add to add 21 and 21, then report the outcome.",
            TestContext.Current.CancellationToken);

        Assert.False(string.IsNullOrWhiteSpace(result));
        Assert.Equal(0, addTool.CallCount);
        Assert.Single(blockingHook.BeforeCalls);
        Assert.Single(blockingHook.AfterCalls);
        Assert.True(blockingHook.AfterCalls[0].Failed);
    }
}
