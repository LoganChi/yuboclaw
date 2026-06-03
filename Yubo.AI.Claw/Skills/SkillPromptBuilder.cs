using System.Text;

namespace Yubo.AI.Claw;

public static class SkillPromptBuilder
{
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

        if (indexSkills.Count > 0)
        {
            sb.AppendLine(SkillIndexRenderer.RenderIndex(indexSkills));
            sb.AppendLine();
        }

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
