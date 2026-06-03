using System.Text.Json;

namespace Yubo.AI.Claw.Tests;

public class McpNativeToolTests
{
    [Fact]
    public void McpNativeTool_MetaDataCorrect()
    {
        var tool = new McpNativeTool();

        Assert.Equal("mcp", tool.Name);
        Assert.NotEmpty(tool.Description);
        Assert.NotEmpty(tool.ParameterSchema);
    }

    [Fact]
    public async Task ExecuteAsync_NoConfig_ReturnsError()
    {
        var tool = new McpNativeTool();
        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "list_tools", server = "test" }),
            CancellationToken.None);

        Assert.Contains("error", result.ToLowerInvariant());
    }

    [Fact]
    public async Task ExecuteAsync_MissingAction_ReturnsError()
    {
        var servers = new Dictionary<string, McpServerConfig>
        {
            ["test"] = new() { Endpoint = "http://localhost:1234" }
        };
        var tool = new McpNativeTool(servers);
        var result = await tool.ExecuteAsync("{}", CancellationToken.None);

        Assert.Contains("error", result.ToLowerInvariant());
    }

    [Fact]
    public async Task ExecuteAsync_MissingServer_ReturnsError()
    {
        var servers = new Dictionary<string, McpServerConfig>
        {
            ["test"] = new() { Endpoint = "http://localhost:1234" }
        };
        var tool = new McpNativeTool(servers);
        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "list_tools" }),
            CancellationToken.None);

        Assert.Contains("error", result.ToLowerInvariant());
    }

    [Fact]
    public async Task ExecuteAsync_UnknownServer_ReturnsError()
    {
        var servers = new Dictionary<string, McpServerConfig>();
        var tool = new McpNativeTool(servers);
        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "list_tools", server = "nonexistent" }),
            CancellationToken.None);

        Assert.Contains("not found", result.ToLowerInvariant());
    }

    [Fact(Skip = "Requires a local MCP server")]
    public async Task ListTools_ReturnsAvailableTools()
    {
        var servers = new Dictionary<string, McpServerConfig>
        {
            ["local"] = new() { Endpoint = "http://localhost:3000" }
        };
        var tool = new McpNativeTool(servers);
        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "list_tools", server = "local" }),
            CancellationToken.None);

        Assert.DoesNotContain("error", result.ToLowerInvariant());
    }

    [Fact]
    public async Task CallTool_MissingToolName_ReturnsError()
    {
        var servers = new Dictionary<string, McpServerConfig>
        {
            ["test"] = new() { Endpoint = "http://localhost:1234" }
        };
        var tool = new McpNativeTool(servers);
        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "call_tool", server = "test" }),
            CancellationToken.None);

        Assert.Contains("error", result.ToLowerInvariant());
    }

    [Fact]
    public async Task UnknownAction_ReturnsError()
    {
        var servers = new Dictionary<string, McpServerConfig>
        {
            ["test"] = new() { Endpoint = "http://localhost:1234" }
        };
        var tool = new McpNativeTool(servers);
        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "destroy", server = "test" }),
            CancellationToken.None);

        Assert.Contains("error", result.ToLowerInvariant());
    }

    [Fact]
    public void ResolveActionDescriptor_CallTool_RequiresApproval()
    {
        var tool = new McpNativeTool();
        var descriptor = tool.ResolveActionDescriptor(
            """{"action":"call_tool","server":"test","tool_name":"do_stuff"}""");

        Assert.True(descriptor.RequiresApproval);
    }

    [Fact]
    public void ResolveActionDescriptor_ListTools_NotMutation()
    {
        var tool = new McpNativeTool();
        var descriptor = tool.ResolveActionDescriptor(
            """{"action":"list_tools","server":"test"}""");

        Assert.False(descriptor.IsMutation);
    }

    [Fact]
    public void SeedToolCatalog_PopulatesCachedCatalog()
    {
        var tool = new McpNativeTool(new Dictionary<string, McpServerConfig>
        {
            ["feishu-docs"] = new() { Endpoint = "https://mcp.example.com/feishu" }
        });

        tool.SeedToolCatalog("feishu-docs", [
            new McpToolDescriptor
            {
                Name = "create_doc",
                Description = "Create document"
            }
        ]);

        var catalog = tool.GetCachedToolCatalog();
        var cached = Assert.Single(catalog.GetTools("feishu-docs"));
        Assert.Equal("create_doc", cached.Name);
    }

    private static string MakeJson(object obj) => JsonSerializer.Serialize(obj);
}
