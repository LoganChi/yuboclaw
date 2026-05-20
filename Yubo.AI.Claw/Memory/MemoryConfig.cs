namespace Yubo.AI.Claw;

/// <summary>
/// Memory 存储配置。
/// </summary>
public sealed class MemoryConfig
{
    public string Provider { get; init; } = "file";
    public string StoragePath { get; init; } = "./memory";
    public int MaxHistoryTurns { get; init; } = 50;
    public int? MaxCachedSessions { get; init; }
    public MemoryRetentionConfig Retention { get; init; } = new();
}

/// <summary>
/// 数据保留策略。
/// </summary>
public sealed class MemoryRetentionConfig
{
    public TimeSpan? SessionTtl { get; init; }
    public TimeSpan? NoteTtl { get; init; }
    public bool ArchiveBeforeDelete { get; init; } = true;
}
