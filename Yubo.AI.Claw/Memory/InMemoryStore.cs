using System.Collections.Concurrent;

namespace Yubo.AI.Claw;

/// <summary>
/// 内存实现的记忆存储。使用 ConcurrentDictionary，线程安全。
/// 适用于测试和单次运行的 Agent。
/// </summary>
public sealed class InMemoryStore : IMemoryStore
{
    private readonly ConcurrentDictionary<string, string> _notes = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Session> _sessions = new(StringComparer.Ordinal);

    public ValueTask<Session?> GetSessionAsync(string sessionId, CancellationToken ct)
    {
        _sessions.TryGetValue(sessionId, out var session);
        return new(session);
    }

    public ValueTask SaveSessionAsync(Session session, CancellationToken ct)
    {
        _sessions[session.Id] = session;
        return ValueTask.CompletedTask;
    }

    public ValueTask DeleteSessionAsync(string sessionId, CancellationToken ct)
    {
        _sessions.TryRemove(sessionId, out _);
        return ValueTask.CompletedTask;
    }

    public ValueTask<IReadOnlyList<string>> ListSessionIdsAsync(CancellationToken ct)
    {
        return new(_sessions.Keys.ToArray());
    }

    public ValueTask<string?> LoadNoteAsync(string key, CancellationToken ct)
    {
        _notes.TryGetValue(key, out var value);
        return new(value);
    }

    public ValueTask SaveNoteAsync(string key, string content, CancellationToken ct)
    {
        _notes[key] = content;
        return ValueTask.CompletedTask;
    }

    public ValueTask DeleteNoteAsync(string key, CancellationToken ct)
    {
        _notes.TryRemove(key, out _);
        return ValueTask.CompletedTask;
    }

    public ValueTask<IReadOnlyList<string>> ListNotesWithPrefixAsync(string prefix, CancellationToken ct)
    {
        var matches = _notes.Keys
            .Where(k => k.StartsWith(prefix, StringComparison.Ordinal))
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();
        return new(matches);
    }

    public ValueTask<IReadOnlyList<NoteSearchResult>> SearchNotesAsync(
        string query, string? prefix, int limit, CancellationToken ct)
    {
        var keys = string.IsNullOrEmpty(prefix)
            ? _notes.Keys
            : _notes.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal));

        var terms = Tokenize(query);
        var results = new List<NoteSearchResult>();

        foreach (var key in keys)
        {
            if (results.Count >= limit) break;

            var content = _notes.GetValueOrDefault(key);
            if (content is null) continue;

            var score = ComputeScore(content, terms);
            if (score > 0)
            {
                results.Add(new NoteSearchResult
                {
                    Key = key,
                    Content = TruncateContent(content, 300),
                    Score = score
                });
            }
        }

        results.Sort((a, b) => b.Score.CompareTo(a.Score));
        return new(results);
    }

    public ValueTask<int> SweepAsync(CancellationToken ct)
    {
        // 纯内存存储无需清理
        return new(0);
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
