using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;

namespace Yubo.AI.Claw;

/// <summary>
/// Rollout 写入器管理器。管理 RolloutWriter 的创建、恢复和生命周期。
/// SQLite 模式：所有事件存储在 rollout_events 表，不再使用 JSONL 文件。
/// </summary>
public sealed class RolloutStore
{
    private readonly IDbContextFactory<ClawDbContext> _factory;
    private readonly ConcurrentDictionary<string, RolloutWriter> _writers = new(StringComparer.Ordinal);

    public RolloutStore(IDbContextFactory<ClawDbContext> factory)
    {
        _factory = factory;
    }

    /// <summary>为新会话创建 RolloutWriter。</summary>
    public RolloutWriter CreateWriter(string sessionId)
    {
        var writer = new RolloutWriter(_factory, sessionId);

        // 写入首行：SessionMeta
        writer.Enqueue(new SessionMetaItem { SessionId = sessionId });

        _writers[sessionId] = writer;
        return writer;
    }

    /// <summary>恢复已有会话的 RolloutWriter（从当前最大 Seq 续写）。</summary>
    public async ValueTask<RolloutWriter?> ResumeWriterAsync(string sessionId, CancellationToken ct)
    {
        var maxSeq = await RolloutReader.GetMaxSeqAsync(_factory, sessionId, ct);
        if (maxSeq < 0)
            return null;

        var writer = new RolloutWriter(_factory, sessionId, startSeq: maxSeq + 1);
        _writers[sessionId] = writer;
        return writer;
    }

    /// <summary>获取或创建 RolloutWriter。如果事件存在则 resume，否则 create。线程安全。</summary>
    public RolloutWriter GetOrCreateWriter(string sessionId)
    {
        return _writers.GetOrAdd(sessionId, id =>
        {
            // 同步检查：如果有事件则续写，否则新建
            var maxSeq = RolloutReader.GetMaxSeqAsync(_factory, id, CancellationToken.None)
                .AsTask().GetAwaiter().GetResult();

            var startSeq = maxSeq >= 0 ? maxSeq + 1 : 0;
            var writer = new RolloutWriter(_factory, id, startSeq);

            if (maxSeq < 0)
            {
                // 新会话：写入 SessionMeta
                writer.Enqueue(new SessionMetaItem { SessionId = id });
            }

            return writer;
        });
    }

    /// <summary>检查指定会话是否有 Rollout 事件。</summary>
    public async ValueTask<bool> HasRolloutAsync(string sessionId, CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        return await db.RolloutEvents.AnyAsync(e => e.SessionId == sessionId, ct);
    }

    /// <summary>列出所有 Rollout 事件对应的 Session ID。</summary>
    public async ValueTask<IReadOnlyList<string>> ListSessionIdsAsync(CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        return await db.RolloutEvents
            .Select(e => e.SessionId)
            .Distinct()
            .ToListAsync(ct);
    }

    /// <summary>关闭并释放指定会话的 Writer。</summary>
    public async ValueTask CloseWriterAsync(string sessionId)
    {
        if (_writers.TryRemove(sessionId, out var writer))
        {
            await writer.FlushAsync();
            await writer.DisposeAsync();
        }
    }

    /// <summary>关闭所有 Writer（应用关闭时调用）。</summary>
    public async ValueTask CloseAllAsync()
    {
        foreach (var kvp in _writers)
        {
            try
            {
                await kvp.Value.FlushAsync();
                await kvp.Value.DisposeAsync();
            }
            catch
            {
                // 关闭时忽略错误
            }
        }
        _writers.Clear();
    }

    /// <summary>获取内部 DbContextFactory（供 RolloutReconstructor 使用）。</summary>
    public IDbContextFactory<ClawDbContext> GetDbContextFactory() => _factory;
}
