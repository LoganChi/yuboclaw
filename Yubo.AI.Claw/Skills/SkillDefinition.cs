namespace Yubo.AI.Claw;

/// <summary>
/// 技能定义：从 SKILL.md 文件解析而来。
/// 每个技能有名称、描述和指令正文，可注入到 Agent 的 system prompt。
/// </summary>
public sealed class SkillDefinition
{
    public required string Name { get; init; }
    public required string Description { get; init; }
    public required string Instructions { get; init; }
    public required string Location { get; init; }
    public SkillMetadata Metadata { get; init; } = new();
    public bool UserInvocable { get; init; } = true;
}

/// <summary>
/// 技能元数据：环境要求（OS、依赖二进制、环境变量）。
/// </summary>
public sealed record SkillMetadata
{
    public bool Always { get; init; }
    public string[] Os { get; init; } = [];
    public string[] RequireBins { get; init; } = [];
    public string[] RequireEnv { get; init; } = [];
}
