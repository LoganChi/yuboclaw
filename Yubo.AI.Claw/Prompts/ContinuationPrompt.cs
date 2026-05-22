using System.Text;

namespace Yubo.AI.Claw;

/// <summary>
/// 续期 Prompt 模板。每个 Turn 开始时追加到 system prompt 末尾。
/// 指导 AI 不缩减目标、必须完成全部要求、完成后调用 update_goal。
/// </summary>
public static class ContinuationPrompt
{
    public static string Render(Goal goal)
    {
        var sb = new StringBuilder();
        sb.AppendLine("<goal_context>");
        sb.AppendLine($"你正在执行一个长期目标。当前是第 {goal.Budget.TurnCount} 个 Turn。");
        sb.AppendLine();
        sb.AppendLine($"目标：{goal.Description}");
        if (!string.IsNullOrEmpty(goal.Summary))
        {
            sb.AppendLine($"上次进度：{goal.Summary}");
        }
        sb.AppendLine();
        sb.AppendLine("要求：");
        sb.AppendLine("- 目标跨 Turn 持续存在，不要缩减目标范围");
        sb.AppendLine("- 粗糙的中间状态可以接受，但最终必须完成全部要求");
        sb.AppendLine("- 必须基于当前实际文件状态工作，不要依赖记忆");
        sb.AppendLine("- 完成后必须调用 update_goal(status=complete) 声明完成");
        sb.AppendLine("- 完成审计要求极度严格：必须逐一验证每个需求点");
        sb.AppendLine("</goal_context>");
        return sb.ToString();
    }
}
