using System.Text.Json;

namespace Yubo.AI.Claw;

/// <summary>
/// 从目录加载 SKILL.md 文件，解析 frontmatter + 指令正文。
/// SKILL.md 格式：
/// ---
/// name: skill-name
/// description: Skill description
/// metadata: {"openclaw":{"os":["win32"],"requireEnv":["API_KEY"]}}
/// ---
/// 指令正文...
/// </summary>
public static class SkillLoader
{
    /// <summary>从目录扫描所有 SKILL.md 文件并解析。</summary>
    public static List<SkillDefinition> LoadFromDirectory(string directory)
    {
        var skills = new List<SkillDefinition>();

        if (!Directory.Exists(directory))
            return skills;

        // 顶层 SKILL.md
        var rootFile = Path.Combine(directory, "SKILL.md");
        if (File.Exists(rootFile))
        {
            var skill = ParseSkillFile(rootFile, directory);
            if (skill is not null) skills.Add(skill);
        }

        // 子目录中的 SKILL.md
        foreach (var subDir in Directory.GetDirectories(directory))
        {
            var skillFile = Path.Combine(subDir, "SKILL.md");
            if (File.Exists(skillFile))
            {
                var skill = ParseSkillFile(skillFile, subDir);
                if (skill is not null) skills.Add(skill);
            }
        }

        return skills;
    }

    /// <summary>解析单个 SKILL.md 文件。</summary>
    public static SkillDefinition? ParseSkillFile(string filePath, string skillDir)
    {
        var content = File.ReadAllText(filePath);
        return ParseSkillContent(content, skillDir);
    }

    /// <summary>解析 SKILL.md 内容（可测试）。</summary>
    public static SkillDefinition? ParseSkillContent(string content, string skillDir)
    {
        if (!content.StartsWith("---"))
            return null;

        var endIndex = content.IndexOf("\n---", 3, StringComparison.Ordinal);
        if (endIndex < 0)
            return null;

        var frontmatter = content[3..endIndex].Trim();
        var body = content[(endIndex + 4)..].Trim();

        string? name = null;
        string? description = null;
        string? metadataJson = null;

        foreach (var rawLine in frontmatter.Split('\n'))
        {
            var line = rawLine.Trim();
            if (string.IsNullOrEmpty(line)) continue;

            var colonIdx = line.IndexOf(':');
            if (colonIdx < 0) continue;

            var key = line[..colonIdx].Trim().ToLowerInvariant();
            var value = line[(colonIdx + 1)..].Trim();

            switch (key)
            {
                case "name":
                    name = value;
                    break;
                case "description":
                    description = value;
                    break;
                case "metadata":
                    metadataJson = value;
                    break;
            }
        }

        if (string.IsNullOrWhiteSpace(name))
            return null;

        description ??= "";
        body = body.Replace("{baseDir}", skillDir);

        return new SkillDefinition
        {
            Name = name,
            Description = description,
            Instructions = body,
            Location = skillDir,
            Metadata = ParseMetadata(metadataJson)
        };
    }

    private static SkillMetadata ParseMetadata(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return new SkillMetadata();

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("openclaw", out var oc))
                return new SkillMetadata();

            var meta = new SkillMetadata();

            if (oc.TryGetProperty("always", out var always))
                meta = meta with { Always = always.GetBoolean() };

            if (oc.TryGetProperty("os", out var os))
                meta = meta with { Os = ReadStringArray(os) };

            if (oc.TryGetProperty("requires", out var req))
            {
                if (req.TryGetProperty("bins", out var bins))
                    meta = meta with { RequireBins = ReadStringArray(bins) };
                if (req.TryGetProperty("env", out var env))
                    meta = meta with { RequireEnv = ReadStringArray(env) };
            }

            return meta;
        }
        catch
        {
            return new SkillMetadata();
        }
    }

    private static string[] ReadStringArray(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Array) return [];
        var result = new string[element.GetArrayLength()];
        for (var i = 0; i < result.Length; i++)
            result[i] = element[i].GetString() ?? "";
        return result;
    }
}
