using System.Collections.Concurrent;

namespace Yubo.AI.Claw;

/// <summary>
/// 定时任务持久化存储。基于 IMemoryStore 的 Note 系统。
/// Key 格式：schedule:{taskId}
/// 内存缓存 + 文件持久化（与 GoalStore 同模式）。
/// </summary>
public sealed class ScheduledTaskStore
{
    private readonly IMemoryStore _store;
    private readonly ConcurrentDictionary<string, ScheduledTask> _cache = new(StringComparer.Ordinal);

    public ScheduledTaskStore(IMemoryStore store)
    {
        _store = store;
    }

    /// <summary>保存任务（创建或更新）</summary>
    public async ValueTask SaveAsync(ScheduledTask task, CancellationToken ct)
    {
        task.UpdatedAt = DateTimeOffset.UtcNow;
        _cache[task.Id] = task;
        var key = NoteKey(task.Id);
        await _store.SaveNoteAsync(key, task.ToJson(), ct);
    }

    /// <summary>根据 ID 加载任务</summary>
    public async ValueTask<ScheduledTask?> LoadAsync(string taskId, CancellationToken ct)
    {
        if (_cache.TryGetValue(taskId, out var cached))
            return cached;

        var key = NoteKey(taskId);
        var json = await _store.LoadNoteAsync(key, ct);
        if (json is null)
            return null;

        var task = ScheduledTask.FromJson(json);
        if (task is not null)
            _cache[taskId] = task;

        return task;
    }

    /// <summary>删除任务</summary>
    public async ValueTask DeleteAsync(string taskId, CancellationToken ct)
    {
        _cache.TryRemove(taskId, out _);
        var key = NoteKey(taskId);
        await _store.DeleteNoteAsync(key, ct);
    }

    /// <summary>列出所有任务</summary>
    public async ValueTask<IReadOnlyList<ScheduledTask>> ListAllAsync(CancellationToken ct)
    {
        var result = new List<ScheduledTask>();

        // 缓存中已有的
        foreach (var task in _cache.Values)
            result.Add(task);

        // 从 store 扫描所有 schedule: 开头的 key，加载缓存中没有的
        var keys = await _store.ListNotesWithPrefixAsync("schedule:", ct);
        foreach (var key in keys)
        {
            var taskId = key.StartsWith("schedule:") ? key["schedule:".Length..] : key;
            if (_cache.ContainsKey(taskId))
                continue;

            var json = await _store.LoadNoteAsync(key, ct);
            if (json is null)
                continue;

            var task = ScheduledTask.FromJson(json);
            if (task is not null)
            {
                _cache[taskId] = task;
                result.Add(task);
            }
        }

        return result;
    }

    /// <summary>列出所有已启用的任务</summary>
    public async ValueTask<IReadOnlyList<ScheduledTask>> ListEnabledAsync(CancellationToken ct)
    {
        var all = await ListAllAsync(ct);
        return all.Where(t => t.Enabled).ToArray();
    }

    private static string NoteKey(string taskId) => $"schedule:{taskId}";
}
