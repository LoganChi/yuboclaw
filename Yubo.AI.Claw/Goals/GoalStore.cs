using System.Collections.Concurrent;

namespace Yubo.AI.Claw;

/// <summary>
/// Goal 持久化存储。基于 IMemoryStore 的 Note 系统实现。
/// Key 格式：goal:{sessionId}
/// 内存缓存 + 文件持久化。
/// </summary>
public sealed class GoalStore
{
    private readonly IMemoryStore _memoryStore;
    private readonly ConcurrentDictionary<string, Goal> _cache = new(StringComparer.Ordinal);

    public GoalStore(IMemoryStore memoryStore)
    {
        _memoryStore = memoryStore;
    }

    /// <summary>加载指定 Session 的 Goal。优先从缓存读取。</summary>
    public async ValueTask<Goal?> LoadAsync(string sessionId, CancellationToken ct)
    {
        if (_cache.TryGetValue(sessionId, out var cached))
            return cached;

        var key = NoteKey(sessionId);
        var json = await _memoryStore.LoadNoteAsync(key, ct);
        if (json is null)
            return null;

        var goal = Goal.FromJson(json);
        if (goal is not null)
            _cache[sessionId] = goal;

        return goal;
    }

    /// <summary>保存 Goal 到持久化存储。</summary>
    public async ValueTask SaveAsync(Goal goal, CancellationToken ct)
    {
        _cache[goal.SessionId] = goal;
        goal.UpdatedAt = DateTimeOffset.UtcNow;

        var key = NoteKey(goal.SessionId);
        await _memoryStore.SaveNoteAsync(key, goal.ToJson(), ct);
    }

    /// <summary>删除指定 Session 的 Goal。</summary>
    public async ValueTask DeleteAsync(string sessionId, CancellationToken ct)
    {
        _cache.TryRemove(sessionId, out _);
        var key = NoteKey(sessionId);
        await _memoryStore.DeleteNoteAsync(key, ct);
    }

    private static string NoteKey(string sessionId) => $"goal:{sessionId}";
}
