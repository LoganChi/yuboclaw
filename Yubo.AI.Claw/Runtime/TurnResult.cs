namespace Yubo.AI.Claw;

/// <summary>
/// 单个 Turn 的执行结果。TurnEngine 根据此结果决定是否续期。
/// </summary>
public enum TurnResult
{
    /// <summary>AI 返回最终文本或调用了 update_goal(complete)。</summary>
    Completed,

    /// <summary>Goal 仍 Active，需要注入 ContinuationPrompt 继续下一个 Turn。</summary>
    NeedsContinuation,

    /// <summary>Token 预算耗尽。</summary>
    BudgetExceeded,

    /// <summary>连续阻塞，无法继续。</summary>
    Blocked,

    /// <summary>达到硬性 Turn 上限。</summary>
    MaxTurnsReached
}
