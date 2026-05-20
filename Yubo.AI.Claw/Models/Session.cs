namespace Yubo.AI.Claw;

public sealed class Session
{
    private int _totalInputTokens;
    private int _totalOutputTokens;
    private readonly List<ChatTurn> _history;

    public string Id { get; }
    public string ChannelId { get; }
    public string SenderId { get; }
    public IReadOnlyList<ChatTurn> History => _history;

    public int TotalInputTokens => _totalInputTokens;
    public int TotalOutputTokens => _totalOutputTokens;

    public Session(string channelId, string senderId)
        : this(Guid.NewGuid().ToString("N"), channelId, senderId, 0, 0, []) { }

    private Session(string id, string channelId, string senderId,
        int totalInputTokens, int totalOutputTokens, List<ChatTurn> history)
    {
        Id = id;
        ChannelId = channelId;
        SenderId = senderId;
        _totalInputTokens = totalInputTokens;
        _totalOutputTokens = totalOutputTokens;
        _history = history;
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

    internal SessionDto ToDto()
    {
        return new SessionDto
        {
            Id = Id,
            ChannelId = ChannelId,
            SenderId = SenderId,
            TotalInputTokens = _totalInputTokens,
            TotalOutputTokens = _totalOutputTokens,
            History = _history.Select(t => new ChatTurnDto
            {
                Role = t.Role,
                Content = t.Content,
                Timestamp = t.Timestamp.ToUnixTimeMilliseconds()
            }).ToList(),
            UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };
    }

    internal static Session FromDto(SessionDto dto)
    {
        var history = dto.History.Select(ChatTurn.FromDto).ToList();
        return new Session(dto.Id, dto.ChannelId, dto.SenderId,
            dto.TotalInputTokens, dto.TotalOutputTokens, history);
    }
}
