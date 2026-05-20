namespace Yubo.AI.Claw.Tests;

public class MemoryTests
{
    // ── InMemoryStore 测试 ────────────────────────────────────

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

    // ── MemoryNoteTool 测试 ───────────────────────────────────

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

    // ── MemorySearchTool 测试 ─────────────────────────────────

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
