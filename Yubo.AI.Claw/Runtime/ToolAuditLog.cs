namespace Yubo.AI.Claw;

/// <summary>
/// 工具调用审计日志：记录每次工具调用的工具名、参数、结果、耗时、是否失败。
/// </summary>
public sealed class ToolAuditLog
{
    private readonly List<ToolAuditEntry> _entries = [];
    private readonly object _lock = new();

    public IReadOnlyList<ToolAuditEntry> Entries
    {
        get
        {
            lock (_lock)
            {
                return _entries.ToList().AsReadOnly();
            }
        }
    }

    public void Record(ToolAuditEntry entry)
    {
        lock (_lock)
        {
            _entries.Add(entry);
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _entries.Clear();
        }
    }
}

public sealed class ToolAuditEntry
{
    public required string ToolName { get; init; }
    public required string Arguments { get; init; }
    public required string Result { get; init; }
    public required TimeSpan Duration { get; init; }
    public required bool Failed { get; init; }
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;
}
