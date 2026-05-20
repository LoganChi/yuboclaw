namespace Yubo.AI.Claw;

public interface IChannelAdapter : IAsyncDisposable
{
    string ChannelId { get; }
    Task StartAsync(CancellationToken ct);
    ValueTask SendAsync(OutboundMessage message, CancellationToken ct);
    event Func<InboundMessage, CancellationToken, ValueTask> OnMessageReceived;
}
