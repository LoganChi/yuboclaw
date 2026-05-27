using System.Collections.Concurrent;
using Yubo.AI.Claw;

namespace Yubo.AI.Claw.Web;

/// <summary>
/// Session 管理器。封装内存缓存 + IMemoryStore 持久化 + Rollout 事件恢复。
/// 查找优先级：内存缓存 → Rollout 事件重建 → IMemoryStore → 新建。
/// </summary>
public sealed class SessionManager
{
    private readonly IMemoryStore _store;
    private readonly RolloutStore? _rolloutStore;
    private readonly ConcurrentDictionary<string, Session> _cache = new(StringComparer.Ordinal);

    public SessionManager(IMemoryStore store, RolloutStore? rolloutStore = null)
    {
        _store = store;
        _rolloutStore = rolloutStore;
    }

    /// <summary>
    /// 获取或创建 Session。查找顺序：内存缓存 → Rollout 事件 → IMemoryStore → 新建。
    /// </summary>
    public async ValueTask<Session> GetOrCreateAsync(
        string sessionId,
        string channelId,
        string senderId,
        CancellationToken ct)
    {
        // 1. 内存缓存
        if (_cache.TryGetValue(sessionId, out var cached))
            return cached;

        // 2. Rollout 事件重建（优先于 IMemoryStore 快照）
        if (_rolloutStore is not null)
        {
            var factory = _rolloutStore.GetDbContextFactory();
            var reconstructed = await RolloutReconstructor.ReconstructAsync(factory, sessionId, ct);
            if (reconstructed is not null)
            {
                _cache[sessionId] = reconstructed;
                return reconstructed;
            }
        }

        // 3. IMemoryStore（兼容旧数据和非 SQLite provider）
        var stored = await _store.GetSessionAsync(sessionId, ct);
        if (stored is not null)
        {
            _cache[sessionId] = stored;
            return stored;
        }

        // 4. 新建（使用指定的 sessionId 作为 Session.Id）
        var session = Session.WithId(sessionId, channelId, senderId);
        _cache[sessionId] = session;
        return session;
    }

    /// <summary>
    /// 持久化 Session（更新缓存 + 写入存储）。
    /// </summary>
    public async ValueTask SaveAsync(Session session, CancellationToken ct)
    {
        _cache[session.Id] = session;
        await _store.SaveSessionAsync(session, ct);
    }

    /// <summary>
    /// 删除 Session。
    /// </summary>
    public async ValueTask DeleteAsync(string sessionId, CancellationToken ct)
    {
        _cache.TryRemove(sessionId, out _);
        await _store.DeleteSessionAsync(sessionId, ct);
    }

    /// <summary>
    /// 尝试加载 Session（缓存 → Rollout → 存储），不创建新 Session。
    /// </summary>
    public async ValueTask<Session?> TryLoadAsync(string sessionId, CancellationToken ct)
    {
        // 1. 内存缓存
        if (_cache.TryGetValue(sessionId, out var cached))
            return cached;

        // 2. Rollout 事件重建
        if (_rolloutStore is not null)
        {
            var factory = _rolloutStore.GetDbContextFactory();
            var reconstructed = await RolloutReconstructor.ReconstructAsync(factory, sessionId, ct);
            if (reconstructed is not null)
            {
                _cache[sessionId] = reconstructed;
                return reconstructed;
            }
        }

        // 3. IMemoryStore
        var stored = await _store.GetSessionAsync(sessionId, ct);
        if (stored is not null)
        {
            _cache[sessionId] = stored;
            return stored;
        }

        return null;
    }

    /// <summary>
    /// 获取缓存的 Session（不查询持久化层）。
    /// </summary>
    public Session? TryGetCached(string sessionId)
    {
        return _cache.TryGetValue(sessionId, out var session) ? session : null;
    }

    /// <summary>
    /// 列出所有缓存的 Session。
    /// </summary>
    public IReadOnlyList<Session> GetAllCached()
    {
        return _cache.Values.ToArray();
    }

    /// <summary>
    /// 列出所有已知 Session ID（缓存 + Rollout + 持久化层）。
    /// </summary>
    public async ValueTask<IReadOnlyList<string>> ListAllSessionIdsAsync(CancellationToken ct)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);

        // 1. 内存缓存
        foreach (var id in _cache.Keys)
            ids.Add(id);

        // 2. 持久化层（IMemoryStore 已经聚合了所有来源）
        var storeIds = await _store.ListSessionIdsAsync(ct);
        foreach (var id in storeIds)
            ids.Add(id);

        // 3. Rollout 事件（可能有仅有事件、没有 Session 快照的情况）
        if (_rolloutStore is not null)
        {
            var rolloutIds = await _rolloutStore.ListSessionIdsAsync(ct);
            foreach (var id in rolloutIds)
                ids.Add(id);
        }

        return ids.ToArray();
    }
}
