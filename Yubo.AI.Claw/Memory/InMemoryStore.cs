using System.Collections.Concurrent;
using System.Text.Json;

namespace Yubo.AI.Claw;

/// <summary>
/// 内存实现的记忆存储。使用 ConcurrentDictionary，线程安全。
/// 适用于测试和单次运行的 Agent。
/// </summary>
public sealed class InMemoryStore : IMemoryStore
{
    private readonly ConcurrentDictionary<string, string> _notes = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Session> _sessions = new(StringComparer.Ordinal);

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
}
