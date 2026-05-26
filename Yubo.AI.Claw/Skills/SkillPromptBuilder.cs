using System.Text;

namespace Yubo.AI.Claw;

/// <summary>
/// 将 Prompt Modules 和 Skills 注入到 Agent 的 system prompt 中。
/// 三层架构：Base Prompt（人设） → Prompt Modules（行为规则） → Skills（领域能力）。
/// </summary>
public static class SkillPromptBuilder
{
    /// <summary>
    /// 从目录加载 Prompt Modules（*.md 文件，按文件名排序）。
    /// </summary>
    public static List<string> LoadPromptModules(string directory)
    {
        var modules = new List<string>();
        if (!Directory.Exists(directory))
            return modules;

        foreach (var file in Directory.GetFiles(directory, "*.md").OrderBy(Path.GetFileName, StringComparer.Ordinal))
        {
            var content = File.ReadAllText(file).Trim();
            if (!string.IsNullOrEmpty(content))
                modules.Add(content);
        }

        return modules;
    }

    /// <summary>
    /// 构建包含 Prompt Modules 和 Skills 的 system prompt。
    /// 格式：Base Prompt + Modules + Skills。
    /// </summary>
    public static string BuildPrompt(string? basePrompt, IReadOnlyList<string> modules, IReadOnlyList<SkillDefinition> skills)
    {
        var sb = new StringBuilder();

        // 第一层：Base Prompt
        if (!string.IsNullOrWhiteSpace(basePrompt))
        {
            sb.AppendLine(basePrompt);
            sb.AppendLine();
        }

        // 第二层：Prompt Modules
        if (modules.Count > 0)
        {
            foreach (var module in modules)
            {
                sb.AppendLine(module);
                sb.AppendLine();
            }
        }

        // 第三层：Skills
        if (skills.Count > 0)
        {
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
        }

        return sb.ToString().TrimEnd();
    }
}
