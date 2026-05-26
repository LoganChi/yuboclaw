namespace Yubo.AI.Claw;

/// <summary>
/// 上下文压缩策略配置。控制何时触发压缩、保留多少用户消息等。
/// </summary>
public sealed class CompactionPolicy
{
    /// <summary>触发压缩的活跃上下文 token 阈值。默认 160K。</summary>
    public int TriggerTokenThreshold { get; init; } = 160_000;

    /// <summary>压缩后保留的最近用户消息 token 预算。默认 20K。</summary>
    public int UserMessageBudgetTokens { get; init; } = 20_000;

    /// <summary>压缩失败时的最大重试次数。默认 2 次。</summary>
    public int MaxRetries { get; init; } = 2;

    /// <summary>是否启用自动压缩。默认 true。</summary>
    public bool Enabled { get; init; } = true;
}

/// <summary>
/// 压缩触发类型。参考 Codex 的三种触发时机。
/// </summary>
public enum CompactionTrigger
{
    /// <summary>Turn 开始前主动检查。</summary>
    PreTurn,

    /// <summary>Turn 中 token overflow 时。</summary>
    MidTurn,

    /// <summary>外部 API 手动触发。</summary>
    Manual
}
