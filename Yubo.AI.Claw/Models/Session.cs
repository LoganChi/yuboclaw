namespace Yubo.AI.Claw;

public sealed class Session
{
    private int _totalInputTokens;
    private int _totalOutputTokens;
    private int _lastKnownContextTokens;
    private readonly List<ChatTurn> _history;
    private readonly object _historyLock = new();

    public string Id { get; }
    public string ChannelId { get; }
    public string SenderId { get; }
    public IReadOnlyList<ChatTurn> History
    {
        get
        {
            lock (_historyLock) { return _history.ToArray(); }
        }
    }

    public int TotalInputTokens => _totalInputTokens;
    public int TotalOutputTokens => _totalOutputTokens;

    /// <summary>API 返回的最近一次 input token 数，用于判断是否需要压缩。</summary>
    public int LastKnownContextTokens => Volatile.Read(ref _lastKnownContextTokens);

    public Session(string channelId, string senderId)
        : this(Guid.NewGuid().ToString("N"), channelId, senderId, 0, 0, 0, []) { }

    /// <summary>使用指定 ID 创建 Session（用于持久化恢复和外部 ID 映射）。</summary>
    public static Session WithId(string id, string channelId, string senderId)
        => new(id, channelId, senderId, 0, 0, 0, []);

    /// <summary>从 Rollout 重建 Session（带历史和元数据）。</summary>
    internal static Session FromRollout(string id, string channelId, string senderId,
        int totalInputTokens, int totalOutputTokens, int lastKnownContextTokens, List<ChatTurn> history)
        => new(id, channelId, senderId, totalInputTokens, totalOutputTokens, lastKnownContextTokens, history);

    private Session(string id, string channelId, string senderId,
        int totalInputTokens, int totalOutputTokens, int lastKnownContextTokens, List<ChatTurn> history)
    {
        Id = id;
        ChannelId = channelId;
        SenderId = senderId;
        _totalInputTokens = totalInputTokens;
        _totalOutputTokens = totalOutputTokens;
        _lastKnownContextTokens = lastKnownContextTokens;
        _history = history;
    }

    public void AddTokenUsage(int inputTokens, int outputTokens)
    {
        Interlocked.Add(ref _totalInputTokens, inputTokens);
        Interlocked.Add(ref _totalOutputTokens, outputTokens);
    }

    public void AddHistory(ChatTurn turn)
    {
        lock (_historyLock) { _history.Add(turn); }
    }

    public void TrimHistory(int maxTurns)
    {
        lock (_historyLock)
        {
            if (_history.Count > maxTurns)
            {
                _history.RemoveRange(0, _history.Count - maxTurns);
            }
        }
    }

    /// <summary>更新 API 返回的活跃上下文 token 数。</summary>
    public void UpdateContextTokens(int tokens)
        => Volatile.Write(ref _lastKnownContextTokens, tokens);

    /// <summary>替换整个历史记录（压缩后调用）。</summary>
    public void ReplaceHistory(List<ChatTurn> newHistory)
    {
        lock (_historyLock)
        {
            _history.Clear();
            _history.AddRange(newHistory);
        }
    }

    /// <summary>获取所有用户消息（用于压缩时保留）。</summary>
    public IReadOnlyList<ChatTurn> GetUserMessages()
    {
        lock (_historyLock)
        {
            return _history.Where(t => t.Role == "user").ToList();
        }
    }

    internal SessionDto ToDto()
    {
        lock (_historyLock)
        {
            return new SessionDto
            {
                Id = Id,
                ChannelId = ChannelId,
                SenderId = SenderId,
                TotalInputTokens = _totalInputTokens,
                TotalOutputTokens = _totalOutputTokens,
                LastKnownContextTokens = _lastKnownContextTokens,
                History = _history.Select(t => new ChatTurnDto
                {
                    Role = t.Role,
                    Content = t.Content,
                    Timestamp = t.Timestamp.ToUnixTimeMilliseconds()
                }).ToList(),
                UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            };
        }
    }

    internal static Session FromDto(SessionDto dto)
    {
        var history = dto.History.Select(ChatTurn.FromDto).ToList();
        return new Session(dto.Id, dto.ChannelId, dto.SenderId,
            dto.TotalInputTokens, dto.TotalOutputTokens,
            dto.LastKnownContextTokens, history);
    }
}
