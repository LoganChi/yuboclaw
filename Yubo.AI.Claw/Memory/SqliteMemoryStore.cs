using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Yubo.AI.Claw;

/// <summary>
/// 基于 EF Core + SQLite 的持久化 Memory 存储。
/// 替代 FileMemoryStore，所有数据存储在单一 claw.db 中。
/// </summary>
public sealed class SqliteMemoryStore : IMemoryStore
{
    private readonly IDbContextFactory<ClawDbContext> _factory;
    private readonly MemoryConfig _config;
    private readonly ConcurrentDictionary<string, Session> _sessionCache = new(StringComparer.Ordinal);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = null
    };

    public SqliteMemoryStore(MemoryConfig config, IDbContextFactory<ClawDbContext> factory)
    {
        _config = config;
        _factory = factory;
    }

    /// <summary>初始化数据库 Schema（EnsureCreated）。</summary>
    public async Task InitializeAsync(CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        await db.Database.EnsureCreatedAsync(ct);
    }

    // ── Session 操作 ──────────────────────────────────────────

    public async ValueTask<Session?> GetSessionAsync(string sessionId, CancellationToken ct)
    {
        if (_sessionCache.TryGetValue(sessionId, out var cached))
            return cached;

        await using var db = await _factory.CreateDbContextAsync(ct);
        var row = await db.Sessions.FindAsync([sessionId], ct);
        if (row is null)
            return null;

        var session = RowToSession(row);
        _sessionCache[sessionId] = session;
        return session;
    }

    public async ValueTask SaveSessionAsync(Session session, CancellationToken ct)
    {
        _sessionCache[session.Id] = session;

        var row = SessionToRow(session);
        await using var db = await _factory.CreateDbContextAsync(ct);

        var existing = await db.Sessions.FindAsync([session.Id], ct);
        if (existing is not null)
        {
            db.Entry(existing).CurrentValues.SetValues(row);
        }
        else
        {
            db.Sessions.Add(row);
        }

        await db.SaveChangesAsync(ct);
    }

    public async ValueTask DeleteSessionAsync(string sessionId, CancellationToken ct)
    {
        _sessionCache.TryRemove(sessionId, out _);

        await using var db = await _factory.CreateDbContextAsync(ct);

        // 删除 Session 元数据
        var session = await db.Sessions.FindAsync([sessionId], ct);
        if (session is not null)
            db.Sessions.Remove(session);

        // 删除关联的 Rollout 事件
        await db.RolloutEvents
            .Where(e => e.SessionId == sessionId)
            .ExecuteDeleteAsync(ct);

        await db.SaveChangesAsync(ct);
    }

    public async ValueTask<IReadOnlyList<string>> ListSessionIdsAsync(CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        return await db.Sessions
            .Select(s => s.Id)
            .ToListAsync(ct);
    }

    // ── Note 操作 ─────────────────────────────────────────────

    public async ValueTask<string?> LoadNoteAsync(string key, CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var note = await db.Notes.FindAsync([key], ct);
        return note?.Content;
    }

    public async ValueTask SaveNoteAsync(string key, string content, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await using var db = await _factory.CreateDbContextAsync(ct);

        var existing = await db.Notes.FindAsync([key], ct);
        if (existing is not null)
        {
            existing.Content = content;
            existing.UpdatedAt = now;
        }
        else
        {
            db.Notes.Add(new NoteRow { Key = key, Content = content, UpdatedAt = now });
        }

        await db.SaveChangesAsync(ct);
    }

    public async ValueTask DeleteNoteAsync(string key, CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        await db.Notes.Where(n => n.Key == key).ExecuteDeleteAsync(ct);
    }

    public async ValueTask<IReadOnlyList<string>> ListNotesWithPrefixAsync(string prefix, CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        return await db.Notes
            .Where(n => n.Key.StartsWith(prefix))
            .Select(n => n.Key)
            .OrderBy(k => k)
            .ToListAsync(ct);
    }

    public async ValueTask<IReadOnlyList<(string Key, string Content)>> LoadNotesWithPrefixAsync(string prefix, CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        return await db.Notes
            .Where(n => n.Key.StartsWith(prefix))
            .Select(n => new ValueTuple<string, string>(n.Key, n.Content))
            .OrderBy(t => t.Item1)
            .ToListAsync(ct);
    }

    // ── 搜索与维护 ────────────────────────────────────────────

    public async ValueTask<IReadOnlyList<NoteSearchResult>> SearchNotesAsync(
        string query, string? prefix, int limit, CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);

        var terms = Tokenize(query);
        if (terms.Length == 0)
            return Array.Empty<NoteSearchResult>();

        var notesQuery = string.IsNullOrEmpty(prefix)
            ? db.Notes
            : db.Notes.Where(n => n.Key.StartsWith(prefix));

        var results = new List<NoteSearchResult>();

        await foreach (var note in notesQuery.AsAsyncEnumerable().WithCancellation(ct))
        {
            var score = ComputeScore(note.Content, terms);
            if (score > 0)
            {
                results.Add(new NoteSearchResult
                {
                    Key = note.Key,
                    Content = TruncateContent(note.Content, 300),
                    Score = score
                });
            }
        }

        results.Sort((a, b) => b.Score.CompareTo(a.Score));
        return results.Take(limit).ToList();
    }

    public async ValueTask<int> SweepAsync(CancellationToken ct)
    {
        var deleted = 0;

        if (_config.Retention.SessionTtl.HasValue)
            deleted += await SweepSessionsAsync(_config.Retention.SessionTtl.Value, ct);

        if (_config.Retention.NoteTtl.HasValue)
            deleted += await SweepNotesAsync(_config.Retention.NoteTtl.Value, ct);

        return deleted;
    }

    // ── 内部方法 ──────────────────────────────────────────────

    private async ValueTask<int> SweepSessionsAsync(TimeSpan ttl, CancellationToken ct)
    {
        var cutoff = (DateTimeOffset.UtcNow - ttl).ToUnixTimeMilliseconds();

        await using var db = await _factory.CreateDbContextAsync(ct);
        var expiredIds = await db.Sessions
            .Where(s => s.UpdatedAt < cutoff)
            .Select(s => s.Id)
            .ToListAsync(ct);

        // 清理缓存
        foreach (var id in expiredIds)
            _sessionCache.TryRemove(id, out _);

        // 批量删除关联的 Rollout 事件
        await db.RolloutEvents
            .Where(e => expiredIds.Contains(e.SessionId))
            .ExecuteDeleteAsync(ct);

        // 删除过期 Session
        var count = await db.Sessions
            .Where(s => s.UpdatedAt < cutoff)
            .ExecuteDeleteAsync(ct);

        return count;
    }

    private async ValueTask<int> SweepNotesAsync(TimeSpan ttl, CancellationToken ct)
    {
        var cutoff = (DateTimeOffset.UtcNow - ttl).ToUnixTimeMilliseconds();

        await using var db = await _factory.CreateDbContextAsync(ct);
        return await db.Notes
            .Where(n => n.UpdatedAt < cutoff)
            .ExecuteDeleteAsync(ct);
    }

    // ── 序列化 ────────────────────────────────────────────────

    private static Session RowToSession(SessionRow row)
    {
        var history = JsonSerializer.Deserialize<List<ChatTurnDto>>(row.HistoryJson, JsonOptions) ?? [];
        var dto = new SessionDto
        {
            Id = row.Id,
            ChannelId = row.ChannelId,
            SenderId = row.SenderId,
            Title = row.Title,
            PromptProfileId = row.PromptProfileId,
            SessionPromptNote = row.SessionPromptNote,
            TotalInputTokens = row.TotalInputTokens,
            TotalOutputTokens = row.TotalOutputTokens,
            LastKnownContextTokens = row.LastKnownContextTokens,
            LastActivityTime = row.LastActivityTime,
            History = history,
            UpdatedAt = row.UpdatedAt
        };
        return Session.FromDto(dto);
    }

    private static SessionRow SessionToRow(Session session)
    {
        var dto = session.ToDto();
        var historyJson = JsonSerializer.Serialize(dto.History, JsonOptions);
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        return new SessionRow
        {
            Id = dto.Id,
            ChannelId = dto.ChannelId,
            SenderId = dto.SenderId,
            Title = dto.Title,
            PromptProfileId = dto.PromptProfileId,
            SessionPromptNote = dto.SessionPromptNote,
            TotalInputTokens = dto.TotalInputTokens,
            TotalOutputTokens = dto.TotalOutputTokens,
            LastKnownContextTokens = dto.LastKnownContextTokens,
            LastActivityTime = dto.LastActivityTime,
            HistoryJson = historyJson,
            CreatedAt = dto.UpdatedAt > 0 ? dto.UpdatedAt : now,
            UpdatedAt = now
        };
    }

    private static double ComputeScore(string content, string[] terms)
    {
        var lower = content.ToLowerInvariant();
        var matchCount = terms.Count(t => lower.Contains(t));
        return matchCount == 0 ? 0 : (double)matchCount / terms.Length;
    }

    private static string[] Tokenize(string query)
    {
        return query.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.ToLowerInvariant())
            .ToArray();
    }

    private static string TruncateContent(string s, int max) =>
        s.Length <= max ? s : s[..max] + "…";
}
