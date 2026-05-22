using System.Text.Json;

namespace Yubo.AI.Claw.Tests;

public class MemoryGetToolTests
{
    // ── 元数据 ─────────────────────────────────────────────

    [Fact]
    public void MemoryGetTool_MetaDataCorrect()
    {
        var store = MemoryStoreFactory.CreateInMemory();
        var tool = new MemoryGetTool(store);

        Assert.Equal("memory_get", tool.Name);
        Assert.NotEmpty(tool.Description);
        Assert.NotEmpty(tool.ParameterSchema);
    }

    // ── 无上下文时返回错误 ─────────────────────────────────

    [Fact]
    public async Task ExecuteAsync_WithoutContext_ReturnsError()
    {
        var store = MemoryStoreFactory.CreateInMemory();
        var tool = new MemoryGetTool(store);

        var result = await tool.ExecuteAsync("{}", CancellationToken.None);

        Assert.Contains("error", result.ToLowerInvariant());
    }

    // ── get: 检索存在的 note ───────────────────────────────

    [Fact]
    public async Task Get_ExistingNote_ReturnsContent()
    {
        var store = MemoryStoreFactory.CreateInMemory();
        await store.SaveNoteAsync("test-sender:pref", "用户偏好：中文", CancellationToken.None);

        var tool = new MemoryGetTool(store);
        var ctx = MakeContext();
        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "get", key = "pref" }), ctx, CancellationToken.None);

        Assert.Contains("用户偏好：中文", result);
    }

    // ── get: 检索不存在的 note ─────────────────────────────

    [Fact]
    public async Task Get_NonExistingNote_ReturnsNotFoundError()
    {
        var store = MemoryStoreFactory.CreateInMemory();
        var tool = new MemoryGetTool(store);
        var ctx = MakeContext();

        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "get", key = "nonexistent" }), ctx, CancellationToken.None);

        Assert.Contains("error", result.ToLowerInvariant());
        Assert.Contains("not found", result.ToLowerInvariant());
    }

    // ── get: 缺少 key 参数 ─────────────────────────────────

    [Fact]
    public async Task Get_MissingKey_ReturnsError()
    {
        var store = MemoryStoreFactory.CreateInMemory();
        var tool = new MemoryGetTool(store);
        var ctx = MakeContext();

        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "get" }), ctx, CancellationToken.None);

        Assert.Contains("error", result.ToLowerInvariant());
    }

    // ── get: 会话隔离 ──────────────────────────────────────

    [Fact]
    public async Task Get_SessionIsolation_OnlySeesOwnNotes()
    {
        var store = MemoryStoreFactory.CreateInMemory();
        await store.SaveNoteAsync("session-a:secret", "A 的秘密", CancellationToken.None);
        await store.SaveNoteAsync("session-b:secret", "B 的秘密", CancellationToken.None);

        var tool = new MemoryGetTool(store);
        var ctxB = MakeContext("channel", "session-b");

        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "get", key = "secret" }), ctxB, CancellationToken.None);

        Assert.Contains("B 的秘密", result);
        Assert.DoesNotContain("A 的秘密", result);
    }

    // ── list: 列出当前会话的所有 note ──────────────────────

    [Fact]
    public async Task List_ReturnsNotesForCurrentSession()
    {
        var store = MemoryStoreFactory.CreateInMemory();
        var sessionId = "session-x";
        await store.SaveNoteAsync($"{sessionId}:note1", "笔记1", CancellationToken.None);
        await store.SaveNoteAsync($"{sessionId}:note2", "笔记2", CancellationToken.None);
        await store.SaveNoteAsync("other-session:note3", "其他会话", CancellationToken.None);

        var tool = new MemoryGetTool(store);
        var ctx = MakeContext("channel", sessionId);

        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "list" }), ctx, CancellationToken.None);

        var doc = JsonDocument.Parse(result);
        var keys = doc.RootElement.GetProperty("keys");
        Assert.Equal(2, keys.GetArrayLength());
    }

    // ── list: 空列表 ───────────────────────────────────────

    [Fact]
    public async Task List_NoNotes_ReturnsEmptyArray()
    {
        var store = MemoryStoreFactory.CreateInMemory();
        var tool = new MemoryGetTool(store);
        var ctx = MakeContext();

        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "list" }), ctx, CancellationToken.None);

        var doc = JsonDocument.Parse(result);
        var keys = doc.RootElement.GetProperty("keys");
        Assert.Equal(0, keys.GetArrayLength());
    }

    // ── 未知 action ────────────────────────────────────────

    [Fact]
    public async Task UnknownAction_ReturnsError()
    {
        var store = MemoryStoreFactory.CreateInMemory();
        var tool = new MemoryGetTool(store);
        var ctx = MakeContext();

        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "delete_all" }), ctx, CancellationToken.None);

        Assert.Contains("error", result.ToLowerInvariant());
    }

    // ── 辅助方法 ────────────────────────────────────────────

    private static ToolExecutionContext MakeContext(string channelId = "test-channel", string senderId = "test-sender")
    {
        return new ToolExecutionContext
        {
            Session = new Session(channelId, senderId),
            ToolName = "memory_get",
            ArgumentsJson = "{}"
        };
    }

    private static string MakeJson(object obj) => JsonSerializer.Serialize(obj);
}
