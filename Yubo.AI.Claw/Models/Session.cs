namespace Yubo.AI.Claw;

public sealed class Session
{
    private int _totalInputTokens;
    private int _totalOutputTokens;
    private int _lastKnownContextTokens;
    private long _lastActivityTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    private readonly List<ChatTurn> _history;
    private readonly List<string> _recentActivatedSkills;
    private readonly List<string> _recentActivatedTools;
    private readonly List<string> _recentActivatedMcpCapabilities;
    private readonly object _historyLock = new();

    public string Id { get; }
    public string ChannelId { get; }
    public string SenderId { get; }
    public string Title { get; private set; } = "";
    public string PromptProfileId { get; private set; } = "";
    public string SessionPromptNote { get; private set; } = "";

    public IReadOnlyList<ChatTurn> History
    {
        get
        {
            lock (_historyLock) { return _history.ToArray(); }
        }
    }

    public IReadOnlyList<string> RecentActivatedSkills
    {
        get
        {
            lock (_historyLock) { return _recentActivatedSkills.ToArray(); }
        }
    }

    public IReadOnlyList<string> RecentActivatedTools
    {
        get
        {
            lock (_historyLock) { return _recentActivatedTools.ToArray(); }
        }
    }

    public IReadOnlyList<string> RecentActivatedMcpCapabilities
    {
        get
        {
            lock (_historyLock) { return _recentActivatedMcpCapabilities.ToArray(); }
        }
    }

    public int TotalInputTokens => _totalInputTokens;
    public int TotalOutputTokens => _totalOutputTokens;
    public int LastKnownContextTokens => Volatile.Read(ref _lastKnownContextTokens);
    public DateTimeOffset LastActivityTime
    {
        get => DateTimeOffset.FromUnixTimeMilliseconds(Volatile.Read(ref _lastActivityTime));
        internal set => Volatile.Write(ref _lastActivityTime, value.ToUnixTimeMilliseconds());
    }

    public Session(string channelId, string senderId)
        : this(Guid.NewGuid().ToString("N"), channelId, senderId, 0, 0, 0, 0, [], [], [], [], "", "", "") { }

    public static Session WithId(string id, string channelId, string senderId)
        => new(id, channelId, senderId, 0, 0, 0, 0, [], [], [], [], "", "", "");

    internal static Session FromRollout(
        string id,
        string channelId,
        string senderId,
        int totalInputTokens,
        int totalOutputTokens,
        int lastKnownContextTokens,
        List<ChatTurn> history,
        List<string>? recentActivatedSkills = null,
        List<string>? recentActivatedTools = null,
        List<string>? recentActivatedMcpCapabilities = null)
    {
        var lastActivityTime = history.Count > 0
            ? history.Last().Timestamp.ToUnixTimeMilliseconds()
            : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        return new(
            id,
            channelId,
            senderId,
            totalInputTokens,
            totalOutputTokens,
            lastKnownContextTokens,
            lastActivityTime,
            history,
            recentActivatedSkills ?? [],
            recentActivatedTools ?? [],
            recentActivatedMcpCapabilities ?? [],
            "",
            "",
            "");
    }

    private Session(
        string id,
        string channelId,
        string senderId,
        int totalInputTokens,
        int totalOutputTokens,
        int lastKnownContextTokens,
        long lastActivityTime,
        List<ChatTurn> history,
        List<string> recentActivatedSkills,
        List<string> recentActivatedTools,
        List<string> recentActivatedMcpCapabilities,
        string title,
        string promptProfileId,
        string sessionPromptNote)
    {
        Id = id;
        ChannelId = channelId;
        SenderId = senderId;
        _totalInputTokens = totalInputTokens;
        _totalOutputTokens = totalOutputTokens;
        _lastKnownContextTokens = lastKnownContextTokens;
        _lastActivityTime = lastActivityTime;
        _history = history;
        _recentActivatedSkills = recentActivatedSkills;
        _recentActivatedTools = recentActivatedTools;
        _recentActivatedMcpCapabilities = recentActivatedMcpCapabilities;
        Title = title;
        PromptProfileId = promptProfileId;
        SessionPromptNote = sessionPromptNote;
    }

    public void AddTokenUsage(int inputTokens, int outputTokens)
    {
        Interlocked.Add(ref _totalInputTokens, inputTokens);
        Interlocked.Add(ref _totalOutputTokens, outputTokens);
    }

    public void AddHistory(ChatTurn turn)
    {
        lock (_historyLock)
        {
            _history.Add(turn);
            Volatile.Write(ref _lastActivityTime, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        }
    }

    public void TrimHistory(int maxTurns)
    {
        lock (_historyLock)
        {
            if (_history.Count > maxTurns)
                _history.RemoveRange(0, _history.Count - maxTurns);
        }
    }

    public void UpdateContextTokens(int tokens)
        => Volatile.Write(ref _lastKnownContextTokens, tokens);

    public void TryAutoTitle()
    {
        if (!string.IsNullOrEmpty(Title))
            return;

        lock (_historyLock)
        {
            var firstUserMsg = _history.FirstOrDefault(t => t.Role == "user")?.Content;
            if (string.IsNullOrEmpty(firstUserMsg))
                return;

            var oneLine = firstUserMsg.Split('\n')[0].Trim();
            Title = oneLine.Length <= 50 ? oneLine : oneLine[..50] + "...";
        }
    }

    public void SetTitle(string title) => Title = title;

    public void SetPromptBinding(string? promptProfileId, string? sessionPromptNote)
    {
        PromptProfileId = promptProfileId?.Trim() ?? "";
        SessionPromptNote = sessionPromptNote?.Trim() ?? "";
    }

    public void ReplaceHistory(List<ChatTurn> newHistory)
    {
        lock (_historyLock)
        {
            _history.Clear();
            _history.AddRange(newHistory);
        }
    }

    public void SetRecentActivatedSkills(IEnumerable<string> skills)
    {
        lock (_historyLock)
        {
            ReplaceRecentValues(_recentActivatedSkills, skills);
        }
    }

    public void SetRecentActivatedTools(IEnumerable<string> tools)
    {
        lock (_historyLock)
        {
            ReplaceRecentValues(_recentActivatedTools, tools);
        }
    }

    public void SetRecentActivatedMcpCapabilities(IEnumerable<string> capabilities)
    {
        lock (_historyLock)
        {
            ReplaceRecentValues(_recentActivatedMcpCapabilities, capabilities);
        }
    }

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
                Title = Title,
                PromptProfileId = PromptProfileId,
                SessionPromptNote = SessionPromptNote,
                TotalInputTokens = _totalInputTokens,
                TotalOutputTokens = _totalOutputTokens,
                LastKnownContextTokens = _lastKnownContextTokens,
                LastActivityTime = Volatile.Read(ref _lastActivityTime),
                RecentActivatedSkills = _recentActivatedSkills.ToList(),
                RecentActivatedTools = _recentActivatedTools.ToList(),
                RecentActivatedMcpCapabilities = _recentActivatedMcpCapabilities.ToList(),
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
        return new Session(
            dto.Id,
            dto.ChannelId,
            dto.SenderId,
            dto.TotalInputTokens,
            dto.TotalOutputTokens,
            dto.LastKnownContextTokens,
            dto.LastActivityTime,
            history,
            dto.RecentActivatedSkills ?? [],
            dto.RecentActivatedTools ?? [],
            dto.RecentActivatedMcpCapabilities ?? [],
            dto.Title ?? "",
            dto.PromptProfileId ?? "",
            dto.SessionPromptNote ?? "");
    }

    private static void ReplaceRecentValues(List<string> target, IEnumerable<string> values)
    {
        target.Clear();
        target.AddRange(
            values.Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => value.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .TakeLast(5));
    }
}
