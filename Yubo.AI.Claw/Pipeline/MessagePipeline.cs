using System.Threading.Channels;

namespace Yubo.AI.Claw;

/// <summary>
/// 基于 BoundedChannel 的消息管道：生产级消息收发基础设施。
/// 支持背压（容量满时 SendAsync 阻塞）、完成信号、多生产者/消费者。
/// </summary>
public sealed class MessagePipeline<T>
{
    private readonly Channel<T> _channel;

    public MessagePipeline(int capacity)
    {
        _channel = Channel.CreateBounded<T>(
            new BoundedChannelOptions(capacity)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = false,
                SingleWriter = false
            });
    }

    /// <summary>发送消息，管道满时阻塞（背压）。</summary>
    public ValueTask SendAsync(T message, CancellationToken ct) =>
        _channel.Writer.WriteAsync(message, ct);

    /// <summary>接收一条消息，管道空时阻塞。</summary>
    public ValueTask<T> ReceiveAsync(CancellationToken ct) =>
        _channel.Reader.ReadAsync(ct);

    /// <summary>标记管道不再接受新消息。</summary>
    public void Complete() => _channel.Writer.TryComplete();

    /// <summary>管道是否已完成（不再接受新消息）。</summary>
    public bool IsCompleted => _channel.Reader.Completion.IsCompleted;
}
