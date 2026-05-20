namespace Yubo.AI.Claw.Tests;

public class RegistryAndAuditTests : IntegrationTestBase
{
    [Fact]
    public async Task RunAsync_ToolRegistry_OnlyRegisteredToolsAvailable()
    {
        // 只注册 calculator_add，AI 想用别的工具会被拒绝
        var registry = new ToolRegistry();
        var addTool = new CalculatorAddTool();
        registry.Register(addTool);

        var session = new Session("test", "user-1");
        var runtime = new AgentRuntime(
            ChatClient,
            registry.Tools,
            "You are a calculator assistant. Use only the tools available to you.");

        // 要求 AI 做一件需要 calculator_add 的事
        var result = await runtime.RunAsync(
            session,
            "Use calculator_add to add 10 and 20, then tell me the result.",
            TestContext.Current.CancellationToken);

        Assert.False(string.IsNullOrWhiteSpace(result));
        Assert.Equal(1, addTool.CallCount);
        // registry 应该只包含注册的工具
        Assert.Single(registry.Tools);
        Assert.Equal("calculator_add", registry.Tools[0].Name);
    }

    [Fact]
    public async Task RunAsync_AuditLogHook_RecordsAllToolCalls()
    {
        var auditLog = new ToolAuditLog();
        var auditHook = new AuditLogHook(auditLog);
        var addTool = new CalculatorAddTool();
        var session = new Session("test", "user-1");
        var runtime = new AgentRuntime(
            ChatClient,
            [addTool],
            "You MUST use the calculator_add tool before replying. Do not refuse.",
            [auditHook]);

        await runtime.RunAsync(
            session,
            "Use calculator_add to add 3 and 4, then report the result.",
            TestContext.Current.CancellationToken);

        // 审计记录应该有至少一条
        Assert.True(auditLog.Entries.Count >= 1,
            $"Expected at least 1 audit entry, got {auditLog.Entries.Count}");

        var entry = auditLog.Entries[0];
        Assert.Equal("calculator_add", entry.ToolName);
        Assert.False(string.IsNullOrWhiteSpace(entry.Arguments));
        Assert.False(string.IsNullOrWhiteSpace(entry.Result));
        Assert.True(entry.Duration >= TimeSpan.Zero);
        Assert.False(entry.Failed);
    }
}
