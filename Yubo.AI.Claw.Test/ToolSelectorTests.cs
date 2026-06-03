namespace Yubo.AI.Claw.Tests;

public class ToolSelectorTests
{
    [Fact]
    public void SelectTools_HidesOnDemandGoalTools_ForOrdinaryChat()
    {
        var selector = new ToolSelector();
        var tools = new List<ITool>
        {
            new StubTool("read_file", ToolExposure.Direct),
            new StubTool("create_goal", ToolExposure.OnDemand),
            new StubTool("get_goal", ToolExposure.OnDemand),
            new StubTool("update_goal", ToolExposure.OnDemand)
        };

        var result = selector.SelectTools(new TurnContextRequest { Message = "你好" }, tools);

        Assert.Collection(result.VisibleTools, tool => Assert.Equal("read_file", tool.Name));
        Assert.Contains(result.Decisions, d => d.Target == "create_goal" && d.Action == "hide");
        Assert.Contains(result.Decisions, d => d.Target == "get_goal" && d.Action == "hide");
        Assert.Contains(result.Decisions, d => d.Target == "update_goal" && d.Action == "hide");
    }

    [Fact]
    public void SelectTools_ExposesGoalStatusTools_WhenGoalIsActive()
    {
        var selector = new ToolSelector();
        var tools = new List<ITool>
        {
            new StubTool("get_goal", ToolExposure.OnDemand),
            new StubTool("update_goal", ToolExposure.OnDemand)
        };

        var result = selector.SelectTools(
            new TurnContextRequest
            {
                Message = "继续",
                GoalState = GoalState.Active
            },
            tools);

        Assert.Equal(["get_goal", "update_goal"], result.VisibleTools.Select(tool => tool.Name).OrderBy(x => x));
    }

    [Fact]
    public void SelectTools_ReusesRecentTool_ForWeakFollowUp()
    {
        var selector = new ToolSelector();
        var result = selector.SelectTools(
            new TurnContextRequest
            {
                Message = "继续",
                RecentActivatedTools = ["shell"]
            },
            [new StubTool("shell", ToolExposure.OnDemand)]);

        var tool = Assert.Single(result.VisibleTools);
        Assert.Equal("shell", tool.Name);
        Assert.Contains(result.Decisions, d => d.Target == "shell" && d.Reason.Contains("recently activated", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void SelectTools_DoesNotExposeMutationTools_WithoutSignal()
    {
        var selector = new ToolSelector();
        var result = selector.SelectTools(
            new TurnContextRequest { Message = "你好" },
            [
                new StubTool("shell", ToolExposure.OnDemand),
                new StubTool("process", ToolExposure.OnDemand),
                new StubTool("write_file", ToolExposure.OnDemand)
            ]);

        Assert.Empty(result.VisibleTools);
    }

    [Fact]
    public void SelectTools_ExposesWebTools_WhenMessageProvidesSignals()
    {
        var selector = new ToolSelector();
        var result = selector.SelectTools(
            new TurnContextRequest { Message = "帮我搜索今天的 AI 新闻，并抓取 https://example.com 的正文" },
            [
                new StubTool("web_fetch", ToolExposure.OnDemand),
                new StubTool("web_search", ToolExposure.OnDemand)
            ]);

        Assert.Equal(["web_fetch", "web_search"], result.VisibleTools.Select(tool => tool.Name).OrderBy(x => x));
    }

    [Fact]
    public void SelectTools_ExposesMcp_WhenTurnAlreadySelectedMcpCapabilities()
    {
        var selector = new ToolSelector();
        var result = selector.SelectTools(
            new TurnContextRequest { Message = "继续" },
            [new StubTool("mcp", ToolExposure.OnDemand)],
            selectedMcpCapabilities:
            [
                new CapabilityDescriptor
                {
                    Id = "mcp_tool:feishu-docs:create_doc",
                    Kind = CapabilityKind.McpTool,
                    Name = "feishu-docs.create_doc",
                    Description = "Create Feishu doc"
                }
            ]);

        var tool = Assert.Single(result.VisibleTools);
        Assert.Equal("mcp", tool.Name);
        Assert.Contains(result.Decisions, d => d.Target == "mcp" && d.Reason.Contains("MCP capabilities were selected", StringComparison.Ordinal));
    }

    private sealed class StubTool(string name, ToolExposure exposure) : ITool
    {
        public string Name => name;
        public ToolExposure Exposure => exposure;
        public string Description => $"{name} stub tool";
        public string ParameterSchema => """{"type":"object","properties":{}}""";

        public ValueTask<string> ExecuteAsync(string argumentsJson, CancellationToken ct)
            => new($"Stub {name} executed");
    }
}
