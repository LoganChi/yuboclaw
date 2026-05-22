namespace Yubo.AI.Claw;

/// <summary>
/// Goal 模式配置。
/// </summary>
public sealed class GoalConfig
{
    /// <summary>硬性 Turn 上限（安全网），防止无限循环。</summary>
    public int MaxTurns { get; set; } = 100;

    /// <summary>连续多少次相同阻塞签名触发 Blocked 状态。</summary>
    public int BlockedThreshold { get; set; } = 3;

    /// <summary>默认 Token 预算。可被 create_goal 的 budget_tokens 参数覆盖。</summary>
    public int? DefaultBudgetTokens { get; set; }

    /// <summary>每 N 个 Turn 强制要求 AI 报告进度。</summary>
    public int ProgressReportInterval { get; set; } = 5;
}
