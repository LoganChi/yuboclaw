using System.Text.Json;

namespace Yubo.AI.Claw.Tests;

public class SessionsToolTests
{
    // ── 元数据 ─────────────────────────────────────────────

    [Fact]
    public void SessionsTool_MetaDataCorrect()
    {
        var store = MemoryStoreFactory.CreateInMemory();
        var tool = new SessionsTool(store);

        Assert.Equal("sessions", tool.Name);
        Assert.NotEmpty(tool.Description);
        Assert.NotEmpty(tool.ParameterSchema);
    }

    // ── 无上下文时返回错误 ─────────────────────────────────

    [Fact]
    public async Task ExecuteAsync_WithoutContext_ReturnsError()
    {
        var store = MemoryStoreFactory.CreateInMemory();
        var tool = new SessionsTool(store);

        var result = await tool.ExecuteAsync("{}", CancellationToken.None);
        Assert.Contains("error", result.ToLowerInvariant());
    }

    // ── list: 列出活动会话 ─────────────────────────────────

    [Fact]
    public async Task List_ReturnsActiveSessions()
    {
        var store = MemoryStoreFactory.CreateInMemory();
        // 手动保存几个 session
        var session1 = new Session("channel-a", "user-1");
        var session2 = new Session("channel-b", "user-2");
        session1.AddHistory(ChatTurn.User("hello"));
        session2.AddHistory(ChatTurn.User("world"));
        await store.SaveSessionAsync(session1, CancellationToken.None);
        await store.SaveSessionAsync(session2, CancellationToken.None);

        var tool = new SessionsTool(store);
        var ctx = MakeContext();

        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "list" }), ctx, CancellationToken.None);

        var doc = JsonDocument.Parse(result);
        var sessions = doc.RootElement.GetProperty("sessions");
        Assert.Equal(2, sessions.GetArrayLength());
    }

    // ── list: 无会话 ───────────────────────────────────────

    [Fact]
    public async Task List_NoSessions_ReturnsEmptyArray()
    {
        var store = MemoryStoreFactory.CreateInMemory();
        var tool = new SessionsTool(store);
        var ctx = MakeContext();

        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "list" }), ctx, CancellationToken.None);

        var doc = JsonDocument.Parse(result);
        var sessions = doc.RootElement.GetProperty("sessions");
        Assert.Equal(0, sessions.GetArrayLength());
    }

    // ── read: 读取会话历史 ─────────────────────────────────

    [Fact]
    public async Task Read_ReturnsSessionHistory()
    {
        var store = MemoryStoreFactory.CreateInMemory();
        var session = new Session("channel-a", "user-1");
        session.AddHistory(ChatTurn.User("你好"));
        session.AddHistory(ChatTurn.Assistant("你好！有什么可以帮助你的？"));
        await store.SaveSessionAsync(session, CancellationToken.None);

        var tool = new SessionsTool(store);
        var ctx = MakeContext();

        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "read", session_id = session.Id }), ctx, CancellationToken.None);

        Assert.Contains("你好", result);
        Assert.Contains("有什么可以帮助你的", result);
    }

    // ── read: 不存在的 session ─────────────────────────────

    [Fact]
    public async Task Read_NonExistingSession_ReturnsError()
    {
        var store = MemoryStoreFactory.CreateInMemory();
        var tool = new SessionsTool(store);
        var ctx = MakeContext();

        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "read", session_id = "nonexistent" }), ctx, CancellationToken.None);

        Assert.Contains("not found", result.ToLowerInvariant());
    }

    // ── read: 缺少 session_id ──────────────────────────────

    [Fact]
    public async Task Read_MissingSessionId_ReturnsError()
    {
        var store = MemoryStoreFactory.CreateInMemory();
        var tool = new SessionsTool(store);
        var ctx = MakeContext();

        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "read" }), ctx, CancellationToken.None);

        Assert.Contains("error", result.ToLowerInvariant());
    }

    // ── 未知 action ────────────────────────────────────────

    [Fact]
    public async Task UnknownAction_ReturnsError()
    {
        var store = MemoryStoreFactory.CreateInMemory();
        var tool = new SessionsTool(store);
        var ctx = MakeContext();

        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "destroy" }), ctx, CancellationToken.None);

        Assert.Contains("error", result.ToLowerInvariant());
    }

    // ── 辅助方法 ────────────────────────────────────────────

    private static ToolExecutionContext MakeContext()
    {
        return new ToolExecutionContext
        {
            Session = new Session("test-channel", "test-sender"),
            ToolName = "sessions",
            ArgumentsJson = "{}"
        };
    }

    private static string MakeJson(object obj) => JsonSerializer.Serialize(obj);
}
