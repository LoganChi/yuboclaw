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

    /// <summary>语义标签，用于 SkillSelector 的 tag 匹配。</summary>
    public string[] Tags { get; init; } = [];

    /// <summary>触发关键词，消息中匹配到时自动激活 skill body。</summary>
    public string[] Triggers { get; init; } = [];

    /// <summary>优先级，值越高越优先。always=true 时默认 100。</summary>
    public int Priority { get; init; }

    /// <summary>作用域层级（User / Project / System / Admin）。</summary>
    public SkillScope Scope { get; init; } = SkillScope.Project;

    public bool UserInvocable { get; init; } = true;
}

/// <summary>技能作用域。</summary>
public enum SkillScope
{
    User,      // 用户全局 ~/.claw/skills/
    Project,   // 项目级 ./Skills/
    System,    // 系统内置
    Admin      // 管理员级别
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
