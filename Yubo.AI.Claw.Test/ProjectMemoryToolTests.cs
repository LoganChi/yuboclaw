using System.Text.Json;

namespace Yubo.AI.Claw.Tests;

public class ProjectMemoryToolTests
{
    // ── 元数据 ─────────────────────────────────────────────

    [Fact]
    public void ProjectMemoryTool_MetaDataCorrect()
    {
        var store = MemoryStoreFactory.CreateInMemory();
        var tool = new ProjectMemoryTool(store, "my-project");

        Assert.Equal("project_memory", tool.Name);
        Assert.NotEmpty(tool.Description);
        Assert.NotEmpty(tool.ParameterSchema);
    }

    // ── 无上下文时返回错误 ─────────────────────────────────

    [Fact]
    public async Task ExecuteAsync_WithoutContext_ReturnsError()
    {
        var store = MemoryStoreFactory.CreateInMemory();
        var tool = new ProjectMemoryTool(store, "my-project");

        var result = await tool.ExecuteAsync("{}", CancellationToken.None);
        Assert.Contains("error", result.ToLowerInvariant());
    }

    // ── save + load 往返 ────────────────────────────────────

    [Fact]
    public async Task SaveAndGet_RoundTrip()
    {
        var store = MemoryStoreFactory.CreateInMemory();
        var tool = new ProjectMemoryTool(store, "yubo-claw");
        var ctx = MakeContext();

        await tool.ExecuteAsync(
            MakeJson(new { action = "save", key = "architecture", content = "使用分层架构" }), ctx, CancellationToken.None);

        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "get", key = "architecture" }), ctx, CancellationToken.None);

        Assert.Contains("使用分层架构", result);
    }

    // ── save 缺少参数 ──────────────────────────────────────

    [Fact]
    public async Task Save_MissingKey_ReturnsError()
    {
        var store = MemoryStoreFactory.CreateInMemory();
        var tool = new ProjectMemoryTool(store, "test-project");
        var ctx = MakeContext();

        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "save", content = "some content" }), ctx, CancellationToken.None);

        Assert.Contains("error", result.ToLowerInvariant());
    }

    [Fact]
    public async Task Save_MissingContent_ReturnsError()
    {
        var store = MemoryStoreFactory.CreateInMemory();
        var tool = new ProjectMemoryTool(store, "test-project");
        var ctx = MakeContext();

        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "save", key = "test" }), ctx, CancellationToken.None);

        Assert.Contains("error", result.ToLowerInvariant());
    }

    // ── get 不存在的 key ───────────────────────────────────

    [Fact]
    public async Task Get_NonExistingKey_ReturnsError()
    {
        var store = MemoryStoreFactory.CreateInMemory();
        var tool = new ProjectMemoryTool(store, "test-project");
        var ctx = MakeContext();

        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "get", key = "nonexistent" }), ctx, CancellationToken.None);

        Assert.Contains("not found", result.ToLowerInvariant());
    }

    // ── list 列出项目笔记 ──────────────────────────────────

    [Fact]
    public async Task List_ReturnsProjectNotes()
    {
        var store = MemoryStoreFactory.CreateInMemory();
        var tool = new ProjectMemoryTool(store, "my-app");
        var ctx = MakeContext();

        await tool.ExecuteAsync(
            MakeJson(new { action = "save", key = "decision1", content = "选用 Redis" }), ctx, CancellationToken.None);
        await tool.ExecuteAsync(
            MakeJson(new { action = "save", key = "decision2", content = "使用 CI/CD" }), ctx, CancellationToken.None);

        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "list" }), ctx, CancellationToken.None);

        var doc = JsonDocument.Parse(result);
        var keys = doc.RootElement.GetProperty("keys");
        Assert.Equal(2, keys.GetArrayLength());
    }

    // ── list 空项目 ────────────────────────────────────────

    [Fact]
    public async Task List_EmptyProject_ReturnsEmptyArray()
    {
        var store = MemoryStoreFactory.CreateInMemory();
        var tool = new ProjectMemoryTool(store, "empty-project");
        var ctx = MakeContext();

        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "list" }), ctx, CancellationToken.None);

        var doc = JsonDocument.Parse(result);
        var keys = doc.RootElement.GetProperty("keys");
        Assert.Equal(0, keys.GetArrayLength());
    }

    // ── search 搜索项目笔记 ────────────────────────────────

    [Fact]
    public async Task Search_FindsMatchingNotes()
    {
        var store = MemoryStoreFactory.CreateInMemory();
        var tool = new ProjectMemoryTool(store, "search-project");
        var ctx = MakeContext();

        await tool.ExecuteAsync(
            MakeJson(new { action = "save", key = "tech-stack", content = "后端使用 ASP.NET Core" }), ctx, CancellationToken.None);
        await tool.ExecuteAsync(
            MakeJson(new { action = "save", key = "deploy", content = "部署到 Kubernetes 集群" }), ctx, CancellationToken.None);

        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "search", query = "ASP.NET" }), ctx, CancellationToken.None);

        Assert.Contains("tech-stack", result);
    }

    // ── search 无匹配 ──────────────────────────────────────

    [Fact]
    public async Task Search_NoMatch_ReturnsEmptyResults()
    {
        var store = MemoryStoreFactory.CreateInMemory();
        var tool = new ProjectMemoryTool(store, "search-project");
        var ctx = MakeContext();

        await tool.ExecuteAsync(
            MakeJson(new { action = "save", key = "note1", content = "一些内容" }), ctx, CancellationToken.None);

        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "search", query = "完全不相关的查询" }), ctx, CancellationToken.None);

        var doc = JsonDocument.Parse(result);
        var results = doc.RootElement.GetProperty("results");
        Assert.Equal(0, results.GetArrayLength());
    }

    // ── delete 删除笔记 ────────────────────────────────────

    [Fact]
    public async Task Delete_RemovesNote()
    {
        var store = MemoryStoreFactory.CreateInMemory();
        var tool = new ProjectMemoryTool(store, "delete-project");
        var ctx = MakeContext();

        await tool.ExecuteAsync(
            MakeJson(new { action = "save", key = "temp", content = "临时笔记" }), ctx, CancellationToken.None);

        var deleteResult = await tool.ExecuteAsync(
            MakeJson(new { action = "delete", key = "temp" }), ctx, CancellationToken.None);

        Assert.Contains("deleted", deleteResult.ToLowerInvariant());

        // 确认已删除
        var getResult = await tool.ExecuteAsync(
            MakeJson(new { action = "get", key = "temp" }), ctx, CancellationToken.None);
        Assert.Contains("not found", getResult.ToLowerInvariant());
    }

    // ── 不同项目隔离 ───────────────────────────────────────

    [Fact]
    public async Task DifferentProjects_AreIsolated()
    {
        var store = MemoryStoreFactory.CreateInMemory();
        var toolA = new ProjectMemoryTool(store, "project-a");
        var toolB = new ProjectMemoryTool(store, "project-b");
        var ctx = MakeContext();

        await toolA.ExecuteAsync(
            MakeJson(new { action = "save", key = "config", content = "项目A配置" }), ctx, CancellationToken.None);
        await toolB.ExecuteAsync(
            MakeJson(new { action = "save", key = "config", content = "项目B配置" }), ctx, CancellationToken.None);

        var resultA = await toolA.ExecuteAsync(
            MakeJson(new { action = "get", key = "config" }), ctx, CancellationToken.None);
        var resultB = await toolB.ExecuteAsync(
            MakeJson(new { action = "get", key = "config" }), ctx, CancellationToken.None);

        Assert.Contains("项目A配置", resultA);
        Assert.Contains("项目B配置", resultB);
    }

    // ── 未知 action ────────────────────────────────────────

    [Fact]
    public async Task UnknownAction_ReturnsError()
    {
        var store = MemoryStoreFactory.CreateInMemory();
        var tool = new ProjectMemoryTool(store, "test-project");
        var ctx = MakeContext();

        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "explode" }), ctx, CancellationToken.None);

        Assert.Contains("error", result.ToLowerInvariant());
    }

    // ── 辅助方法 ────────────────────────────────────────────

    private static ToolExecutionContext MakeContext()
    {
        return new ToolExecutionContext
        {
            Session = new Session("test-channel", "test-sender"),
            ToolName = "project_memory",
            ArgumentsJson = "{}"
        };
    }

    private static string MakeJson(object obj) => JsonSerializer.Serialize(obj);
}
