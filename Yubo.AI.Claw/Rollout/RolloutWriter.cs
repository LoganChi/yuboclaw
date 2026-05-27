using System.Text.Json;
using System.Threading.Channels;

namespace Yubo.AI.Claw;

/// <summary>
/// 基于 Channel 的异步 JSONL 写入器。C# 等价于 Codex 的 mpsc channel + rollout_writer。
///
/// 关键设计：
/// - FlushAsync 只排空当前缓冲，不关闭 Channel（可重复 Flush）
/// - DisposeAsync 才真正关闭 Channel（生命周期终止）
/// - 这样同一个 Writer 可以跨多次请求复用
/// </summary>
public sealed class RolloutWriter : IAsyncDisposable
{
    private readonly Channel<RolloutItem> _channel;
    private readonly string _filePath;
    private readonly JsonSerializerOptions _jsonOptions = new() { WriteIndented = false };
    private readonly SemaphoreSlim _flushLock = new(1, 1);
    private int _disposed;
    private int _enqueuedCount;

    public string FilePath => _filePath;
    public int EnqueuedCount => Volatile.Read(ref _enqueuedCount);

    public RolloutWriter(string filePath)
    {
        _filePath = filePath;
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
    /// 排空当前缓冲的事件并确保文件写入完成。不关闭 Channel，可重复调用。
    /// 实现方式：向 Channel 写入一个 flush marker，后台循环遇到 marker 时刷盘。
    /// </summary>
    public async ValueTask FlushAsync(CancellationToken ct = default)
    {
        if (_disposed == 1) return;

        await _flushLock.WaitAsync(ct);
        try
        {
            // 写入一个空的 flush 标记（不会被序列化，只触发刷盘）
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
        var dir = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        await using var writer = new StreamWriter(_filePath, append: true, System.Text.Encoding.UTF8)
        {
            AutoFlush = false
        };

        await foreach (var item in _channel.Reader.ReadAllAsync())
        {
            if (item is FlushMarkerItem marker)
            {
                await writer.FlushAsync();
                marker.Complete();
                continue;
            }

            var json = JsonSerializer.Serialize(item, item.GetType(), _jsonOptions);
            await writer.WriteLineAsync(json);
        }

        await writer.FlushAsync();
    }

    /// <summary>内部使用的 flush 标记项，不会写入文件。</summary>
    private sealed class FlushMarkerItem(TaskCompletionSource tcs) : RolloutItem
    {
        public void Complete() => tcs.TrySetResult();
    }
}
