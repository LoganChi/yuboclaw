using System.Text;

namespace Yubo.AI.Claw;

/// <summary>
/// 生成 Skill Level 0 索引段，只包含 name + description + tags，
/// 约 1 行/skill，常驻 system prompt 中。
/// </summary>
public static class SkillIndexRenderer
{
    public static string RenderIndex(IReadOnlyList<SkillDefinition> skills)
    {
        if (skills.Count == 0)
            return "";

        var sb = new StringBuilder();
        sb.AppendLine("# Available Skills");
        sb.AppendLine();

        foreach (var skill in skills)
        {
            var tagStr = skill.Tags.Length > 0
                ? $" (tags: {string.Join(", ", skill.Tags)})"
                : "";

            sb.AppendLine($"- **{skill.Name}**: {skill.Description}{tagStr}");
        }

        return sb.ToString().TrimEnd();
    }
}
