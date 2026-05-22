using System.Text;

namespace Yubo.AI.Claw;

/// <summary>
/// 预算耗尽 Prompt 模板。Token 预算耗尽时注入，指导 AI 优雅收尾。
/// </summary>
public static class BudgetLimitPrompt
{
    public static string Render(Goal goal)
    {
        var sb = new StringBuilder();
        sb.AppendLine("<goal_context>");
        sb.AppendLine("Token 预算即将耗尽。");
        if (goal.Budget.TotalBudgetTokens.HasValue)
        {
            sb.AppendLine($"已消耗 {goal.Budget.ConsumedTokens}/{goal.Budget.TotalBudgetTokens.Value} tokens。");
        }
        sb.AppendLine($"已执行 {goal.Budget.TurnCount} 个 Turn。");
        sb.AppendLine();
        sb.AppendLine("要求：");
        sb.AppendLine("- 不要开始新工作");
        sb.AppendLine("- 尽快收尾当前进行中的任务");
        sb.AppendLine("- 总结当前进度，给用户留出清晰的下一步操作指引");
        sb.AppendLine("- 调用 update_goal(status=complete, summary=进度总结)");
        sb.AppendLine("</goal_context>");
        return sb.ToString();
    }
}
