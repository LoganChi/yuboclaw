using System.Text;

namespace Yubo.AI.Claw;

/// <summary>
/// 将激活的 Skills 注入到 Agent 的 system prompt 中。
/// </summary>
public static class SkillPromptBuilder
{
    /// <summary>
    /// 构建包含技能指令的 system prompt。
    /// 格式：原始 prompt + 技能区块。
    /// </summary>
    public static string BuildPrompt(string? basePrompt, IReadOnlyList<SkillDefinition> skills)
    {
        var sb = new StringBuilder();

        if (!string.IsNullOrWhiteSpace(basePrompt))
        {
            sb.AppendLine(basePrompt);
            sb.AppendLine();
        }

        if (skills.Count == 0)
            return sb.ToString().TrimEnd();

        sb.AppendLine("# Available Skills");
        sb.AppendLine();

        foreach (var skill in skills)
        {
            sb.AppendLine($"## {skill.Name}");
            sb.AppendLine(skill.Description);
            sb.AppendLine();

            if (!string.IsNullOrWhiteSpace(skill.Instructions))
            {
                sb.AppendLine(skill.Instructions);
                sb.AppendLine();
            }
        }

        return sb.ToString().TrimEnd();
    }
}
