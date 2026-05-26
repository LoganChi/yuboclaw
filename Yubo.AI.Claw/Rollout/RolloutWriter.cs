using System.Text.Json;
using System.Threading.Channels;

namespace Yubo.AI.Claw;

/// <summary>
/// 基于 Channel 的异步 JSONL 写入器。C# 等价于 Codex 的 mpsc channel + rollout_writer。
/// </summary>
public sealed class RolloutWriter : IAsyncDisposable
{
    private readonly Channel<RolloutItem> _channel;
    private readonly string _filePath;
    private readonly Task _writeLoop;
    private readonly JsonSerializerOptions _jsonOptions = new() { WriteIndented = false };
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

        _writeLoop = Task.Run(WriteLoopAsync);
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

    /// <summary>等待 channel 排空并确保文件写入完成。</summary>
    public async ValueTask FlushAsync(CancellationToken ct = default)
    {
        _channel.Writer.TryComplete();
        await _writeLoop.WaitAsync(ct);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        _channel.Writer.TryComplete();
        await _writeLoop;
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
            var json = JsonSerializer.Serialize(item, item.GetType(), _jsonOptions);
            await writer.WriteLineAsync(json);
        }

        await writer.FlushAsync();
    }
}
