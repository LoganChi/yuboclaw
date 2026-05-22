namespace Yubo.AI.Claw;

/// <summary>
/// Goal 状态机枚举。Goal 模式下 AI 的长期目标经历以下状态流转：
/// Active ⇄ Paused → Blocked → BudgetLimited → Complete
/// </summary>
public enum GoalState
{
    Active,
    Paused,
    Blocked,
    BudgetLimited,
    Complete
}
