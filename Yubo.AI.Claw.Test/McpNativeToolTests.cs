using System.Text.Json;

namespace Yubo.AI.Claw.Tests;

public class McpNativeToolTests
{
    // ── 元数据 ─────────────────────────────────────────────

    [Fact]
    public void McpNativeTool_MetaDataCorrect()
    {
        var tool = new McpNativeTool();

        Assert.Equal("mcp", tool.Name);
        Assert.NotEmpty(tool.Description);
        Assert.NotEmpty(tool.ParameterSchema);
    }

    // ── 无配置时返回错误 ───────────────────────────────────

    [Fact]
    public async Task ExecuteAsync_NoConfig_ReturnsError()
    {
        var tool = new McpNativeTool();
        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "list_tools", server = "test" }),
            CancellationToken.None);

        Assert.Contains("error", result.ToLowerInvariant());
    }

    // ── 缺少 action ───────────────────────────────────────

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

    // ── 缺少 server 参数 ──────────────────────────────────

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

    // ── 未知 server ────────────────────────────────────────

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

    // ── list_tools: 真实 MCP 服务器 ─────────────────────────

    [Fact(Skip = "需要本地 MCP 服务器运行")]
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

    // ── call_tool: 缺少工具名 ──────────────────────────────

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

    // ── 未知 action ────────────────────────────────────────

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

    // ── 治理描述符 ─────────────────────────────────────────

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

    // ── 辅助方法 ────────────────────────────────────────────

    private static string MakeJson(object obj) => JsonSerializer.Serialize(obj);
}
