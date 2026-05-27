using System.Text.Json;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;

namespace Yubo.AI.Claw;

/// <summary>
/// 基于 Channel 的异步 Rollout 事件写入器。
/// 后台循环从 Channel 消费事件并批量写入 SQLite rollout_events 表。
/// 保留 FlushMarker 模式：FlushAsync 不关闭 Channel，可重复调用。
/// </summary>
public sealed class RolloutWriter : IAsyncDisposable
{
    private readonly Channel<RolloutItem> _channel;
    private readonly IDbContextFactory<ClawDbContext> _factory;
    private readonly string _sessionId;
    private readonly JsonSerializerOptions _jsonOptions = new() { WriteIndented = false };
    private readonly SemaphoreSlim _flushLock = new(1, 1);
    private int _disposed;
    private int _enqueuedCount;
    private int _seqCounter;

    public string SessionId => _sessionId;
    public int EnqueuedCount => Volatile.Read(ref _enqueuedCount);

    public RolloutWriter(IDbContextFactory<ClawDbContext> factory, string sessionId, int startSeq = 0)
    {
        _factory = factory;
        _sessionId = sessionId;
        _seqCounter = startSeq;
        _channel = Channel.CreateBounded<RolloutItem>(new BoundedChannelOptions(256)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false
        });

        // 启动后台写入循环
        _ = WriteLoopAsync();
    }

    /// <summary>非阻塞入队。</summary>
    public void Enqueue(RolloutItem item)
    {
        if (_disposed == 1) return;
        if (_channel.Writer.TryWrite(item))
        {
            Interlocked.Increment(ref _enqueuedCount);
        }
    }

    /// <summary>
    /// 排空当前缓冲的事件并确保写入 SQLite。不关闭 Channel，可重复调用。
    /// </summary>
    public async ValueTask FlushAsync(CancellationToken ct = default)
    {
        if (_disposed == 1) return;

        await _flushLock.WaitAsync(ct);
        try
        {
            var tcs = new TaskCompletionSource();
            _channel.Writer.TryWrite(new FlushMarkerItem(tcs));
            await tcs.Task.WaitAsync(ct);
        }
        finally
        {
            _flushLock.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        _channel.Writer.TryComplete();
        // 给后台循环时间排空剩余事件
        await Task.Delay(100);
    }

    private async Task WriteLoopAsync()
    {
        var batch = new List<RolloutEventRow>();

        await foreach (var item in _channel.Reader.ReadAllAsync())
        {
            if (item is FlushMarkerItem marker)
            {
                // 先把积攒的批次写入
                if (batch.Count > 0)
                {
                    await FlushBatchAsync(batch);
                    batch.Clear();
                }
                marker.Complete();
                continue;
            }

            // 序列化事件
            var type = item.GetType().Name;
            var payload = JsonSerializer.Serialize(item, item.GetType(), _jsonOptions);
            var seq = Interlocked.Increment(ref _seqCounter) - 1;
            var timestamp = item.Timestamp.ToUnixTimeMilliseconds();

            batch.Add(new RolloutEventRow
            {
                SessionId = _sessionId,
                Seq = seq,
                Type = type,
                PayloadJson = payload,
                Timestamp = timestamp
            });

            // 批次达到阈值时自动写入
            if (batch.Count >= 32)
            {
                await FlushBatchAsync(batch);
                batch.Clear();
            }
        }

        // Channel 关闭后，排空剩余批次
        if (batch.Count > 0)
        {
            await FlushBatchAsync(batch);
        }
    }

    private async Task FlushBatchAsync(List<RolloutEventRow> batch)
    {
        try
        {
            await using var db = await _factory.CreateDbContextAsync();
            db.RolloutEvents.AddRange(batch);
            await db.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[RolloutWriter] SQLite 批量写入失败: {ex.Message}");
        }
    }

    /// <summary>内部使用的 flush 标记项，不会写入数据库。</summary>
    private sealed class FlushMarkerItem(TaskCompletionSource tcs) : RolloutItem
    {
        public void Complete() => tcs.TrySetResult();
    }
}
