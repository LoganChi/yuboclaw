namespace Yubo.AI.Claw;

/// <summary>
/// Goal 的 Token 预算追踪。支持双层会计：
/// - Turn 级增量：每次 Turn 的 non_cached_input + output
/// - Wall Clock：实际经过的时间（可选）
/// </summary>
public sealed class GoalBudget
{
    public int? TotalBudgetTokens { get; init; }
    public int ConsumedTokens { get; set; }
    public DateTimeOffset StartedAt { get; init; } = DateTimeOffset.UtcNow;
    public int TurnCount { get; set; }
    public TimeSpan? WallClockLimit { get; init; }

    /// <summary>缓存 Token 不计入预算（鼓励长上下文复用）。</summary>
    public bool IsBudgetExceeded =>
        TotalBudgetTokens.HasValue && ConsumedTokens >= TotalBudgetTokens.Value;

    /// <summary>
    /// 墙上时钟暂停补偿。等待用户输入期间不计入 WallClock。
    /// </summary>
    private TimeSpan _wallClockPausedOffset = TimeSpan.Zero;
    private DateTimeOffset _wallClockPausedAt;

    /// <summary>Wall Clock 超时检查（扣除暂停时间）。</summary>
    public bool IsWallClockExceeded =>
        WallClockLimit.HasValue &&
        (DateTimeOffset.UtcNow - StartedAt - _wallClockPausedOffset) > WallClockLimit.Value;

    /// <summary>累计工具调用总次数（跨所有 Turn），用于死循环防控。</summary>
    public int TotalToolCalls { get; set; }

    public void RecordTurn(int deltaTokens)
    {
        ConsumedTokens += deltaTokens;
        TurnCount++;
    }

    /// <summary>暂停墙上时钟计时（等待用户输入时调用）。</summary>
    public void PauseWallClock() => _wallClockPausedAt = DateTimeOffset.UtcNow;

    /// <summary>恢复墙上时钟计时，将暂停时间计入补偿。</summary>
    public void ResumeWallClock()
    {
        if (_wallClockPausedAt != default)
        {
            _wallClockPausedOffset += DateTimeOffset.UtcNow - _wallClockPausedAt;
            _wallClockPausedAt = default;
        }
    }
}
