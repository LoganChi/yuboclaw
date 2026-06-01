using System.Text;

namespace Yubo.AI.Claw;

public static class SkillPromptBuilder
{
    public static List<string> LoadPromptModules(string directory)
    {
        return LoadPromptModuleDefinitions(directory)
            .Select(m => m.Content)
            .ToList();
    }

    public static List<PromptModuleDefinition> LoadPromptModuleDefinitions(string directory)
    {
        var modules = new List<PromptModuleDefinition>();
        if (!Directory.Exists(directory))
            return modules;

        foreach (var file in Directory.GetFiles(directory, "*.md").OrderBy(Path.GetFileName, StringComparer.Ordinal))
        {
            var content = File.ReadAllText(file).Trim();
            if (string.IsNullOrEmpty(content))
                continue;

            modules.Add(new PromptModuleDefinition
            {
                Name = Path.GetFileNameWithoutExtension(file),
                Content = content,
                SourcePath = file
            });
        }

        return modules;
    }

    /// <summary>
    /// 构建完整 system prompt：base prompt + modules + skill index + skill body。
    /// </summary>
    public static string BuildPrompt(
        string? basePrompt,
        IReadOnlyList<string> modules,
        IReadOnlyList<SkillDefinition> skills)
    {
        // 向后兼容：旧调用路径，全量注入所有 skill body
        var sb = new StringBuilder();

        if (!string.IsNullOrWhiteSpace(basePrompt))
        {
            sb.AppendLine(basePrompt);
            sb.AppendLine();
        }

        foreach (var module in modules)
        {
            sb.AppendLine(module);
            sb.AppendLine();
        }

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

    /// <summary>
    /// 新的三段式构建：base prompt + modules + skill index (Level 0) + skill body (Level 1)。
    /// </summary>
    public static string BuildPrompt(
        string? basePrompt,
        IReadOnlyList<string> modules,
        IReadOnlyList<SkillDefinition> indexSkills,
        IReadOnlyList<SkillDefinition> bodySkills)
    {
        var sb = new StringBuilder();

        if (!string.IsNullOrWhiteSpace(basePrompt))
        {
            sb.AppendLine(basePrompt);
            sb.AppendLine();
        }

        foreach (var module in modules)
        {
            sb.AppendLine(module);
            sb.AppendLine();
        }

        // Level 0: 所有 skill 的轻量索引
        if (indexSkills.Count > 0)
        {
            sb.AppendLine(SkillIndexRenderer.RenderIndex(indexSkills));
            sb.AppendLine();
        }

        // Level 1: 命中的 skill body
        foreach (var skill in bodySkills)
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
