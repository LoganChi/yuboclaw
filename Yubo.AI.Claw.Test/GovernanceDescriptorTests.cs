namespace Yubo.AI.Claw.Tests;

public class GovernanceDescriptorTests
{
    [Fact]
    public void HighRiskTool_BlockedByDefault()
    {
        var catalog = new ToolGovernanceDescriptorCatalog();
        catalog.Register(new ToolGovernanceDescriptor
        {
            ToolName = "shell_exec",
            RiskLevel = ToolRiskLevel.Critical,
            IsMutation = true,
            Description = "Execute shell commands"
        });

        var resolver = new ToolActionPolicyResolver(catalog);
        var decision = resolver.Resolve("shell_exec", "{}");

        Assert.Equal(GovernanceAction.Block, decision.Action);
        Assert.Contains("risk", decision.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void LowRiskReadTool_AllowedByDefault()
    {
        var catalog = new ToolGovernanceDescriptorCatalog();
        catalog.Register(new ToolGovernanceDescriptor
        {
            ToolName = "read_file",
            RiskLevel = ToolRiskLevel.Low,
            IsMutation = false,
            Description = "Read file contents"
        });

        var resolver = new ToolActionPolicyResolver(catalog);
        var decision = resolver.Resolve("read_file", "{}");

        Assert.Equal(GovernanceAction.Allow, decision.Action);
    }

    [Fact]
    public void MutationTool_RequiresApproval()
    {
        var catalog = new ToolGovernanceDescriptorCatalog();
        catalog.Register(new ToolGovernanceDescriptor
        {
            ToolName = "write_file",
            RiskLevel = ToolRiskLevel.Medium,
            IsMutation = true,
            Description = "Write to a file"
        });

        var resolver = new ToolActionPolicyResolver(catalog);
        var decision = resolver.Resolve("write_file", "{}");

        Assert.Equal(GovernanceAction.RequireApproval, decision.Action);
    }

    [Fact]
    public void UnknownTool_AllowedByDefault()
    {
        var catalog = new ToolGovernanceDescriptorCatalog();
        var resolver = new ToolActionPolicyResolver(catalog);
        var decision = resolver.Resolve("unknown_tool", "{}");

        Assert.Equal(GovernanceAction.Allow, decision.Action);
    }
}
