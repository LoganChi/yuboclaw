namespace Yubo.AI.Claw.Tests;

public class MemoryTests
{
    // ── InMemoryStore 基础测试 ────────────────────────────────────

    [Fact]
    public async Task InMemoryStore_SaveAndLoad_RoundTrip()
    {
        var store = new InMemoryStore();
        await store.SaveNoteAsync("user:pref", "dark mode enabled", CancellationToken.None);

        var loaded = await store.LoadNoteAsync("user:pref", CancellationToken.None);
        Assert.Equal("dark mode enabled", loaded);
    }

    [Fact]
    public async Task InMemoryStore_LoadNonexistent_ReturnsNull()
    {
        var store = new InMemoryStore();
        var result = await store.LoadNoteAsync("nonexistent", CancellationToken.None);
        Assert.Null(result);
    }

    [Fact]
    public async Task InMemoryStore_Delete_RemovesNote()
    {
        var store = new InMemoryStore();
        await store.SaveNoteAsync("temp", "will be deleted", CancellationToken.None);
        await store.DeleteNoteAsync("temp", CancellationToken.None);

        var result = await store.LoadNoteAsync("temp", CancellationToken.None);
        Assert.Null(result);
    }

    [Fact]
    public async Task InMemoryStore_ListNotesWithPrefix_ReturnsMatch()
    {
        var store = new InMemoryStore();
        await store.SaveNoteAsync("project:a:note1", "content1", CancellationToken.None);
        await store.SaveNoteAsync("project:a:note2", "content2", CancellationToken.None);
        await store.SaveNoteAsync("project:b:note3", "content3", CancellationToken.None);

        var result = await store.ListNotesWithPrefixAsync("project:a:", CancellationToken.None);
        Assert.Equal(2, result.Count);
        Assert.Contains("project:a:note1", result);
        Assert.Contains("project:a:note2", result);
    }

    [Fact]
    public async Task InMemoryStore_DeleteSession()
    {
        var store = new InMemoryStore();
        var session = new Session("ch1", "user1");
        await store.SaveSessionAsync(session, CancellationToken.None);
        await store.DeleteSessionAsync(session.Id, CancellationToken.None);

        var loaded = await store.GetSessionAsync(session.Id, CancellationToken.None);
        Assert.Null(loaded);
    }

    [Fact]
    public async Task InMemoryStore_SearchNotes_ReturnsScoredResults()
    {
        var store = new InMemoryStore();
        await store.SaveNoteAsync("pref:lang", "English language", CancellationToken.None);
        await store.SaveNoteAsync("pref:theme", "Dark mode enabled", CancellationToken.None);
        await store.SaveNoteAsync("pref:editor", "English dictionary plugin", CancellationToken.None);

        var results = await store.SearchNotesAsync("English", null, 10, CancellationToken.None);

        Assert.Equal(2, results.Count);
        Assert.Equal("pref:lang", results[0].Key);
        Assert.True(results[0].Score > 0);
    }

    [Fact]
    public async Task InMemoryStore_SearchNotes_WithPrefix()
    {
        var store = new InMemoryStore();
        await store.SaveNoteAsync("a:test", "hello world", CancellationToken.None);
        await store.SaveNoteAsync("b:test", "hello world", CancellationToken.None);

        var results = await store.SearchNotesAsync("hello", "a:", 10, CancellationToken.None);
        Assert.Single(results);
        Assert.Equal("a:test", results[0].Key);
    }

    [Fact]
    public async Task InMemoryStore_Sweep_ReturnsZero()
    {
        var store = new InMemoryStore();
        var deleted = await store.SweepAsync(CancellationToken.None);
        Assert.Equal(0, deleted);
    }

    // ── Session DTO 序列化 ────────────────────────────────────────

    [Fact]
    public void Session_ToDto_FromDto_RoundTrip()
    {
        var session = new Session("channel1", "sender1");
        session.AddHistory(ChatTurn.User("hello"));
        session.AddHistory(ChatTurn.Assistant("hi there"));
        session.AddTokenUsage(100, 50);

        var dto = session.ToDto();
        Assert.Equal(session.Id, dto.Id);
        Assert.Equal("channel1", dto.ChannelId);
        Assert.Equal("sender1", dto.SenderId);
        Assert.Equal(100, dto.TotalInputTokens);
        Assert.Equal(50, dto.TotalOutputTokens);
        Assert.Equal(2, dto.History.Count);

        var restored = Session.FromDto(dto);
        Assert.Equal(session.Id, restored.Id);
        Assert.Equal("channel1", restored.ChannelId);
        Assert.Equal(2, restored.History.Count);
        Assert.Equal(100, restored.TotalInputTokens);
        Assert.Equal(50, restored.TotalOutputTokens);
    }

    // ── MemoryNoteTool 测试 ───────────────────────────────────────

    [Fact]
    public async Task MemoryNoteTool_WriteAndRead_RoundTrip()
    {
        var store = new InMemoryStore();
        var tool = new MemoryNoteTool(store);

        var writeResult = await tool.ExecuteAsync(
            """{"action": "write", "key": "test:pref", "content": "English language"}""", CancellationToken.None);
        Assert.Contains("Saved", writeResult);

        var readResult = await tool.ExecuteAsync(
            """{"action": "read", "key": "test:pref"}""", CancellationToken.None);
        Assert.Contains("English language", readResult);
    }

    [Fact]
    public async Task MemoryNoteTool_ReadNonexistent_ReturnsNotFound()
    {
        var store = new InMemoryStore();
        var tool = new MemoryNoteTool(store);

        var result = await tool.ExecuteAsync(
            """{"action": "read", "key": "nonexistent"}""", CancellationToken.None);
        Assert.Contains("No note found", result);
    }

    [Fact]
    public async Task MemoryNoteTool_Delete_Note()
    {
        var store = new InMemoryStore();
        await store.SaveNoteAsync("temp", "will be deleted", CancellationToken.None);
        var tool = new MemoryNoteTool(store);

        var result = await tool.ExecuteAsync(
            """{"action": "delete", "key": "temp"}""", CancellationToken.None);
        Assert.Contains("Deleted", result);

        var loaded = await store.LoadNoteAsync("temp", CancellationToken.None);
        Assert.Null(loaded);
    }

    [Fact]
    public async Task MemoryNoteTool_DeleteNonexistent_ReturnsNotFound()
    {
        var store = new InMemoryStore();
        var tool = new MemoryNoteTool(store);

        var result = await tool.ExecuteAsync(
            """{"action": "delete", "key": "nonexistent"}""", CancellationToken.None);
        Assert.Contains("No note found", result);
    }

    [Fact]
    public void MemoryNoteTool_WriteAction_IsMutation()
    {
        var tool = new MemoryNoteTool(new InMemoryStore());
        var descriptor = tool.ResolveActionDescriptor("""{"action": "write", "key": "test"}""");
        Assert.True(descriptor.IsMutation);
    }

    [Fact]
    public void MemoryNoteTool_ReadAction_IsNotMutation()
    {
        var tool = new MemoryNoteTool(new InMemoryStore());
        var descriptor = tool.ResolveActionDescriptor("""{"action": "read", "key": "test"}""");
        Assert.False(descriptor.IsMutation);
    }

    [Fact]
    public void MemoryNoteTool_DeleteAction_IsMutation()
    {
        var tool = new MemoryNoteTool(new InMemoryStore());
        var descriptor = tool.ResolveActionDescriptor("""{"action": "delete", "key": "test"}""");
        Assert.True(descriptor.IsMutation);
    }

    // ── MemorySearchTool 测试 ─────────────────────────────────────

    [Fact]
    public async Task MemorySearchTool_Search_ReturnsMatch()
    {
        var store = new InMemoryStore();
        await store.SaveNoteAsync("pref:lang", "English", CancellationToken.None);
        await store.SaveNoteAsync("pref:theme", "Dark mode", CancellationToken.None);

        var tool = new MemorySearchTool(store);
        var result = await tool.ExecuteAsync(
            """{"query": "English"}""", CancellationToken.None);

        Assert.Contains("Matches: 1", result);
        Assert.Contains("pref:lang", result);
    }

    [Fact]
    public async Task MemorySearchTool_Search_ShowsScore()
    {
        var store = new InMemoryStore();
        await store.SaveNoteAsync("test", "hello world hello", CancellationToken.None);

        var tool = new MemorySearchTool(store);
        var result = await tool.ExecuteAsync(
            """{"query": "hello"}""", CancellationToken.None);

        Assert.Contains("score:", result);
    }

    [Fact]
    public async Task MemorySearchTool_NoMatch_ReturnsEmpty()
    {
        var store = new InMemoryStore();
        await store.SaveNoteAsync("test", "hello world", CancellationToken.None);

        var tool = new MemorySearchTool(store);
        var result = await tool.ExecuteAsync(
            """{"query": "xyz_not_exist"}""", CancellationToken.None);

        Assert.Contains("No matching", result);
    }
}
