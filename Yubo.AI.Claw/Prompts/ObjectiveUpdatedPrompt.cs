using System.Text;

namespace Yubo.AI.Claw;

/// <summary>
/// 目标更新 Prompt 模板。用户修改目标描述时注入。
/// </summary>
public static class ObjectiveUpdatedPrompt
{
    public static string Render(Goal goal)
    {
        var sb = new StringBuilder();
        sb.AppendLine("<goal_context>");
        sb.AppendLine("用户更新了目标。新目标取代旧目标。");
        sb.AppendLine();
        sb.AppendLine($"新目标：{goal.Description}");
        sb.AppendLine();
        sb.AppendLine("要求：");
        sb.AppendLine("- 放弃只服务于旧目标的工作");
        sb.AppendLine("- 以新目标为准继续执行");
        sb.AppendLine("</goal_context>");
        return sb.ToString();
    }
}
