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

    /// <summary>Wall Clock 超时检查。</summary>
    public bool IsWallClockExceeded =>
        WallClockLimit.HasValue && DateTimeOffset.UtcNow - StartedAt > WallClockLimit.Value;

    /// <summary>累计工具调用总次数（跨所有 Turn），用于死循环防控。</summary>
    public int TotalToolCalls { get; set; }

    public void RecordTurn(int deltaTokens)
    {
        ConsumedTokens += deltaTokens;
        TurnCount++;
    }
}
