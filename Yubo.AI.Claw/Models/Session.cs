namespace Yubo.AI.Claw;

public sealed class Session
{
    private int _totalInputTokens;
    private int _totalOutputTokens;
    private readonly List<ChatTurn> _history = [];

    public string Id { get; }
    public string ChannelId { get; }
    public string SenderId { get; }
    public IReadOnlyList<ChatTurn> History => _history;

    public int TotalInputTokens => _totalInputTokens;
    public int TotalOutputTokens => _totalOutputTokens;

    public Session(string channelId, string senderId)
    {
        Id = Guid.NewGuid().ToString("N");
        ChannelId = channelId;
        SenderId = senderId;
    }

    public void AddTokenUsage(int inputTokens, int outputTokens)
    {
        Interlocked.Add(ref _totalInputTokens, inputTokens);
        Interlocked.Add(ref _totalOutputTokens, outputTokens);
    }

    public void AddHistory(ChatTurn turn)
    {
        _history.Add(turn);
    }

    public void TrimHistory(int maxTurns)
    {
        if (_history.Count > maxTurns)
        {
            _history.RemoveRange(0, _history.Count - maxTurns);
        }
    }
}
