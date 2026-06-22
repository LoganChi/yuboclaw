using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;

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
    /// <summary>从目录扫描所有 SKILL.md 文件，解析并过滤不满足依赖的 skill。</summary>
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
            if (skill is not null && CheckRequirements(skill))
                skills.Add(skill);
        }

        // 子目录中的 SKILL.md
        foreach (var subDir in Directory.GetDirectories(directory))
        {
            // 商店安装的 skill（store- 前缀）：读 meta.json，Enabled=false 时跳过。
            // 非 store- 前缀（仓库内置 skill）不碰，照常加载。
            // 失败/缺字段时按 enabled=true 处理，兼容老数据 + 防御性。
            var dirName = Path.GetFileName(subDir);
            if (dirName.StartsWith("store-", StringComparison.OrdinalIgnoreCase))
            {
                if (!IsStoreSkillEnabled(subDir))
                    continue;
            }

            var skillFile = Path.Combine(subDir, "SKILL.md");
            if (File.Exists(skillFile))
            {
                var skill = ParseSkillFile(skillFile, subDir);
                if (skill is not null && CheckRequirements(skill))
                    skills.Add(skill);
            }
        }

        return skills;
    }

    /// <summary>
    /// 读取 store- 前缀目录下的 meta.json，判断 Enabled 字段。
    /// meta.json 不存在 / 解析失败 / 无 Enabled 字段时返回 true（向后兼容）。
    /// </summary>
    private static bool IsStoreSkillEnabled(string skillDir)
    {
        var metaFile = Path.Combine(skillDir, "meta.json");
        if (!File.Exists(metaFile)) return true;

        try
        {
            var json = File.ReadAllText(metaFile);
            using var doc = JsonDocument.Parse(json);
            // 没出现 Enabled 字段视为 true（兼容历史 meta.json）
            if (!doc.RootElement.TryGetProperty("Enabled", out var enabledEl))
                return true;
            return enabledEl.ValueKind == JsonValueKind.False ? false : true;
        }
        catch
        {
            // meta.json 损坏/JSON 错误：不阻断加载，按启用处理。
            return true;
        }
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
        string[]? tags = null;
        string[]? triggers = null;
        int? priority = null;
        SkillScope? scope = null;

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
                case "tags":
                    tags = ParseStringArray(value);
                    break;
                case "triggers":
                    triggers = ParseStringArray(value);
                    break;
                case "priority":
                    if (int.TryParse(value, out var p))
                        priority = p;
                    break;
                case "scope":
                    scope = ParseScope(value);
                    break;
            }
        }

        if (string.IsNullOrWhiteSpace(name))
            return null;

        description ??= "";
        body = body.Replace("{baseDir}", skillDir);

        // 自动内联 SKILL.md 中引用的子文件（如 [text](pptxgenjs.md)）
        body = InlineReferencedFiles(body, skillDir);

        var metadata = ParseMetadata(metadataJson);

        return new SkillDefinition
        {
            Name = name,
            Description = description,
            Instructions = body,
            Location = skillDir,
            Metadata = metadata,
            Tags = tags ?? [],
            Triggers = triggers ?? [],
            Priority = priority ?? (metadata.Always ? 100 : 0),
            Scope = scope ?? SkillScope.Project
        };
    }

    // ── 子文件内联 ──────────────────────────────────────────

    /// <summary>
    /// 扫描 body 中的 markdown 链接引用（如 [text](file.md)），
    /// 将本地存在的文件内容内联到 body 中，避免 AI 浪费步数去查找。
    /// 同时也将相对路径的代码引用（如 scripts/xxx.py）替换为绝对路径。
    /// </summary>
    private static string InlineReferencedFiles(string body, string skillDir)
    {
        // 匹配 [任意文本](相对路径) 且不含 http:// https:// 的链接
        var linkPattern = new Regex(@"\[([^\]]+)\]\((?!https?://)([^)]+)\)");

        var alreadyInlined = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string result = body;

        result = linkPattern.Replace(result, match =>
        {
            var linkText = match.Groups[1].Value;
            var linkTarget = match.Groups[2].Value;

            // 跳过锚点链接和外部 URL
            if (linkTarget.StartsWith('#') || linkTarget.StartsWith("mailto:"))
                return match.Value;

            var fullPath = Path.GetFullPath(Path.Combine(skillDir, linkTarget));

            if (!File.Exists(fullPath))
                return match.Value; // 文件不存在，保留原始链接

            var ext = Path.GetExtension(fullPath).ToLowerInvariant();

            // .md 文件：内联完整内容
            if (ext == ".md")
            {
                if (alreadyInlined.Contains(fullPath))
                    return $"*(see {linkText} above)*";
                alreadyInlined.Add(fullPath);

                var fileContent = File.ReadAllText(fullPath).Trim();
                return $"\n\n---\n\n## {linkText} ({linkTarget})\n\n{fileContent}\n\n---\n\n";
            }

            // 其他文件类型（如 .py, .js）：替换为绝对路径
            return $"[{linkText}]({fullPath})";
        });

        return result;
    }

    private static string[] ParseStringArray(string value)
    {
        // 支持 JSON 数组格式: ["a", "b", "c"]
        value = value.Trim();
        if (value.StartsWith('['))
        {
            try
            {
                using var doc = JsonDocument.Parse(value);
                return ReadStringArray(doc.RootElement);
            }
            catch
            {
                return [];
            }
        }

        // 支持逗号分隔格式: a, b, c
        return value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    private static SkillScope ParseScope(string value)
    {
        return value.Trim().ToLowerInvariant() switch
        {
            "user" => SkillScope.User,
            "system" => SkillScope.System,
            "admin" => SkillScope.Admin,
            _ => SkillScope.Project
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

            // 扁平格式兼容：requireBins / requireEnv 直接在 openclaw 下
            if (oc.TryGetProperty("requireBins", out var flatBins))
                meta = meta with { RequireBins = ReadStringArray(flatBins) };
            if (oc.TryGetProperty("requireEnv", out var flatEnv))
                meta = meta with { RequireEnv = ReadStringArray(flatEnv) };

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

    // ── 依赖检查 ────────────────────────────────────────────

    /// <summary>
    /// 检查 skill 的依赖是否满足。always=true 时跳过所有检查。
    /// </summary>
    internal static bool CheckRequirements(SkillDefinition skill)
    {
        var meta = skill.Metadata;

        if (meta.Always)
            return true;

        // OS 门控
        if (meta.Os.Length > 0)
        {
            var currentOs = GetCurrentOs();
            if (!meta.Os.Contains(currentOs, StringComparer.OrdinalIgnoreCase))
                return false;
        }

        // 必需的环境变量
        foreach (var envVar in meta.RequireEnv)
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(envVar)))
                return false;
        }

        // 必需的二进制文件
        foreach (var bin in meta.RequireBins)
        {
            if (!IsBinaryOnPath(bin))
                return false;
        }

        return true;
    }

    private static string GetCurrentOs()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX)) return "darwin";
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux)) return "linux";
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return "win32";
        return "unknown";
    }

    private static readonly ConcurrentDictionary<string, bool> _binaryCache = new(StringComparer.Ordinal);

    private static bool IsBinaryOnPath(string binaryName)
    {
        return _binaryCache.GetOrAdd(binaryName, static name =>
        {
            var pathVar = Environment.GetEnvironmentVariable("PATH") ?? "";
            var separator = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? ';' : ':';

            foreach (var dir in pathVar.Split(separator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    var fullPath = Path.Combine(dir, name);
                    if (File.Exists(fullPath))
                        return true;
                    if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                    {
                        if (File.Exists(fullPath + ".exe") || File.Exists(fullPath + ".cmd"))
                            return true;
                    }
                }
                catch { /* skip inaccessible */ }
            }
            return false;
        });
    }
}
