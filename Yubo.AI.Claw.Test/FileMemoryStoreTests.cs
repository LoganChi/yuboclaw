namespace Yubo.AI.Claw.Tests;

public class FileMemoryStoreTests : IAsyncLifetime
{
    private readonly string _tempDir;
    private readonly FileMemoryStore _store;

    public FileMemoryStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"claw-test-{Guid.NewGuid():N}");
        _store = new FileMemoryStore(new MemoryConfig
        {
            StoragePath = _tempDir,
            Retention = new MemoryRetentionConfig
            {
                SessionTtl = TimeSpan.FromDays(30),
                ArchiveBeforeDelete = true
            }
        });
    }

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
        return ValueTask.CompletedTask;
    }

    // ── Session CRUD ──────────────────────────────────────────────

    [Fact]
    public async Task SaveAndGetSession_RoundTrip()
    {
        var session = new Session("ch1", "user1");
        session.AddHistory(ChatTurn.User("hello"));
        session.AddHistory(ChatTurn.Assistant("hi"));
        session.AddTokenUsage(100, 50);

        await _store.SaveSessionAsync(session, CancellationToken.None);
        var loaded = await _store.GetSessionAsync(session.Id, CancellationToken.None);

        Assert.NotNull(loaded);
        Assert.Equal(session.Id, loaded.Id);
        Assert.Equal("ch1", loaded.ChannelId);
        Assert.Equal("user1", loaded.SenderId);
        Assert.Equal(2, loaded.History.Count);
        Assert.Equal(100, loaded.TotalInputTokens);
        Assert.Equal(50, loaded.TotalOutputTokens);
    }

    [Fact]
    public async Task GetSession_Nonexistent_ReturnsNull()
    {
        var result = await _store.GetSessionAsync("nonexistent", CancellationToken.None);
        Assert.Null(result);
    }

    [Fact]
    public async Task DeleteSession_RemovesFile()
    {
        var session = new Session("ch1", "user1");
        await _store.SaveSessionAsync(session, CancellationToken.None);
        await _store.DeleteSessionAsync(session.Id, CancellationToken.None);

        var loaded = await _store.GetSessionAsync(session.Id, CancellationToken.None);
        Assert.Null(loaded);
    }

    [Fact]
    public async Task SaveSession_OverwritesExisting()
    {
        var session = new Session("ch1", "user1");
        await _store.SaveSessionAsync(session, CancellationToken.None);

        session.AddHistory(ChatTurn.User("extra message"));
        await _store.SaveSessionAsync(session, CancellationToken.None);

        var loaded = await _store.GetSessionAsync(session.Id, CancellationToken.None);
        Assert.NotNull(loaded);
        Assert.Single(loaded.History);
    }

    [Fact]
    public async Task SaveSession_CreatesDirectoryStructure()
    {
        var customDir = Path.Combine(_tempDir, "custom-nested", "path");
        var store = new FileMemoryStore(new MemoryConfig { StoragePath = customDir });
        var session = new Session("ch1", "user1");

        await store.SaveSessionAsync(session, CancellationToken.None);
        Assert.True(Directory.Exists(Path.Combine(customDir, "sessions")));
    }

    // ── Note CRUD ─────────────────────────────────────────────────

    [Fact]
    public async Task SaveAndLoadNote_RoundTrip()
    {
        await _store.SaveNoteAsync("user:pref", "dark mode enabled", CancellationToken.None);
        var loaded = await _store.LoadNoteAsync("user:pref", CancellationToken.None);

        Assert.Equal("dark mode enabled", loaded);
    }

    [Fact]
    public async Task SaveNote_CreatesNestedDirectory()
    {
        await _store.SaveNoteAsync("project:sub:deep:key", "content", CancellationToken.None);
        var loaded = await _store.LoadNoteAsync("project:sub:deep:key", CancellationToken.None);
        Assert.Equal("content", loaded);
    }

    [Fact]
    public async Task LoadNote_Nonexistent_ReturnsNull()
    {
        var result = await _store.LoadNoteAsync("nonexistent", CancellationToken.None);
        Assert.Null(result);
    }

    [Fact]
    public async Task DeleteNote_RemovesFile()
    {
        await _store.SaveNoteAsync("temp", "will be deleted", CancellationToken.None);
        await _store.DeleteNoteAsync("temp", CancellationToken.None);

        var loaded = await _store.LoadNoteAsync("temp", CancellationToken.None);
        Assert.Null(loaded);
    }

    [Fact]
    public async Task OverwriteNote_UpdatesContent()
    {
        await _store.SaveNoteAsync("key", "original", CancellationToken.None);
        await _store.SaveNoteAsync("key", "updated", CancellationToken.None);

        var loaded = await _store.LoadNoteAsync("key", CancellationToken.None);
        Assert.Equal("updated", loaded);
    }

    [Fact]
    public async Task ListNotesWithPrefix_ReturnsMatchedKeys()
    {
        await _store.SaveNoteAsync("project:a:note1", "content1", CancellationToken.None);
        await _store.SaveNoteAsync("project:a:note2", "content2", CancellationToken.None);
        await _store.SaveNoteAsync("project:b:note3", "content3", CancellationToken.None);

        var result = await _store.ListNotesWithPrefixAsync("project:a:", CancellationToken.None);
        Assert.Equal(2, result.Count);
        Assert.Contains("project:a:note1", result);
        Assert.Contains("project:a:note2", result);
    }

    // ── 安全检查 ──────────────────────────────────────────────────

    [Fact]
    public async Task SaveNote_PathTraversal_Throws()
    {
        await Assert.ThrowsAsync<ArgumentException>(
            () => _store.SaveNoteAsync("..:etc:passwd", "hacked", CancellationToken.None).AsTask());
    }

    [Fact]
    public async Task SaveNote_EmptySegment_Throws()
    {
        await Assert.ThrowsAsync<ArgumentException>(
            () => _store.SaveNoteAsync("user::pref", "content", CancellationToken.None).AsTask());
    }

    // ── 损坏隔离 ──────────────────────────────────────────────────

    [Fact]
    public async Task CorruptSession_IsIsolated()
    {
        var sessionsDir = Path.Combine(_tempDir, "sessions");
        var corruptPath = Path.Combine(sessionsDir, "corrupt-session.json");

        // 写入损坏的 JSON
        await File.WriteAllTextAsync(corruptPath, "{invalid json");

        var result = await _store.GetSessionAsync("corrupt-session", CancellationToken.None);
        Assert.Null(result);

        // 原文件应被重命名为 .corrupt
        Assert.False(File.Exists(corruptPath));
        var corruptFiles = Directory.GetFiles(sessionsDir, "*.corrupt-*");
        Assert.Single(corruptFiles);
    }

    // ── 搜索 ──────────────────────────────────────────────────────

    [Fact]
    public async Task SearchNotes_FindsMatchingNotes()
    {
        await _store.SaveNoteAsync("pref:lang", "English language", CancellationToken.None);
        await _store.SaveNoteAsync("pref:theme", "Dark mode", CancellationToken.None);
        await _store.SaveNoteAsync("pref:editor", "English dictionary", CancellationToken.None);

        var results = await _store.SearchNotesAsync("English", null, 10, CancellationToken.None);

        Assert.Equal(2, results.Count);
        Assert.All(results, r => Assert.True(r.Score > 0));
    }

    [Fact]
    public async Task SearchNotes_WithPrefix_FiltersCorrectly()
    {
        await _store.SaveNoteAsync("a:note", "hello world", CancellationToken.None);
        await _store.SaveNoteAsync("b:note", "hello world", CancellationToken.None);

        var results = await _store.SearchNotesAsync("hello", "a:", 10, CancellationToken.None);
        Assert.Single(results);
        Assert.Equal("a:note", results[0].Key);
    }

    [Fact]
    public async Task SearchNotes_NoMatch_ReturnsEmpty()
    {
        await _store.SaveNoteAsync("test", "hello world", CancellationToken.None);
        var results = await _store.SearchNotesAsync("xyz_not_exist", null, 10, CancellationToken.None);
        Assert.Empty(results);
    }

    [Fact]
    public async Task SearchNotes_RespectsLimit()
    {
        for (var i = 0; i < 10; i++)
        {
            await _store.SaveNoteAsync($"note:{i}", $"hello world {i}", CancellationToken.None);
        }

        var results = await _store.SearchNotesAsync("hello", null, 3, CancellationToken.None);
        Assert.True(results.Count <= 3);
    }

    // ── Sweep 清理 ────────────────────────────────────────────────

    [Fact]
    public async Task Sweep_ArchivesExpiredSessions()
    {
        var session = new Session("ch1", "user1");
        await _store.SaveSessionAsync(session, CancellationToken.None);

        // 手动修改文件时间使其过期
        var sessionPath = Path.Combine(_tempDir, "sessions", $"{session.Id}.json");
        File.SetLastWriteTimeUtc(sessionPath, DateTime.UtcNow.AddDays(-60));

        var deleted = await _store.SweepAsync(CancellationToken.None);

        Assert.Equal(1, deleted);
        Assert.False(File.Exists(sessionPath));

        // 归档文件应存在
        var archiveDir = Path.Combine(_tempDir, "archive");
        Assert.True(Directory.Exists(archiveDir));
        Assert.Single(Directory.GetFiles(archiveDir, "*.json"));
    }

    [Fact]
    public async Task Sweep_KeepsActiveSessions()
    {
        var session = new Session("ch1", "user1");
        await _store.SaveSessionAsync(session, CancellationToken.None);

        var deleted = await _store.SweepAsync(CancellationToken.None);

        Assert.Equal(0, deleted);
        var loaded = await _store.GetSessionAsync(session.Id, CancellationToken.None);
        Assert.NotNull(loaded);
    }

    // ── MemoryStoreFactory ────────────────────────────────────────

    [Fact]
    public void Factory_CreatesInMemoryStore()
    {
        var store = MemoryStoreFactory.Create(new MemoryConfig { Provider = "memory" });
        Assert.IsType<InMemoryStore>(store);
    }

    [Fact]
    public void Factory_CreatesFileStore()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"claw-factory-test-{Guid.NewGuid():N}");
        try
        {
            var store = MemoryStoreFactory.Create(new MemoryConfig
            {
                Provider = "file",
                StoragePath = tempDir
            });
            Assert.IsType<FileMemoryStore>(store);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void Factory_UnknownProvider_Throws()
    {
        Assert.Throws<ArgumentException>(
            () => MemoryStoreFactory.Create(new MemoryConfig { Provider = "unknown" }));
    }
}
