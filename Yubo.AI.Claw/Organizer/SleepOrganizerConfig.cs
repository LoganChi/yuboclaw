namespace Yubo.AI.Claw;

/// <summary>
/// Sleep Organizer 配置 — 空闲时自动整理会话记忆。
/// </summary>
public sealed class SleepOrganizerConfig
{
    private int _idleThresholdMinutes = 30;
    private int _pollIntervalSeconds = 120;
    private int _maxConcurrentOrganizing = 2;
    private int _maxSessionsPerRun = 10;
    private int _minSessionTurns = 6;

    /// <summary>是否启用</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>空闲触发阈值（分钟）— 所有会话无活动超过此时间后触发整理。最小1分钟。</summary>
    public int IdleThresholdMinutes
    {
        get => _idleThresholdMinutes;
        init => _idleThresholdMinutes = Math.Max(1, value);
    }

    /// <summary>轮询间隔（秒）。最小10秒。</summary>
    public int PollIntervalSeconds
    {
        get => _pollIntervalSeconds;
        init => _pollIntervalSeconds = Math.Max(10, value);
    }

    /// <summary>最大并发整理任务数。最小1。</summary>
    public int MaxConcurrentOrganizing
    {
        get => _maxConcurrentOrganizing;
        init => _maxConcurrentOrganizing = Math.Max(1, value);
    }

    /// <summary>单次整理最多处理的会话数。最小1。</summary>
    public int MaxSessionsPerRun
    {
        get => _maxSessionsPerRun;
        init => _maxSessionsPerRun = Math.Max(1, value);
    }

    /// <summary>最少对话轮数 — 少于此值的会话跳过摘要。最小1。</summary>
    public int MinSessionTurns
    {
        get => _minSessionTurns;
        init => _minSessionTurns = Math.Max(1, value);
    }
}
