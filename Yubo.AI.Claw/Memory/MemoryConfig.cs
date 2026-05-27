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

    /// <summary>
    /// SQLite 连接字符串。为 null 时使用默认值 Data Source={StoragePath}/claw.db。
    /// </summary>
    public string? ConnectionString { get; init; }

    /// <summary>获取有效的 SQLite 连接字符串。</summary>
    public string GetConnectionString()
    {
        if (!string.IsNullOrWhiteSpace(ConnectionString))
            return ConnectionString;

        var dbPath = Path.GetFullPath(Path.Combine(StoragePath, "claw.db"));
        return $"Data Source={dbPath}";
    }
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
