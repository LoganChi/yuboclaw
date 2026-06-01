namespace Yubo.AI.Claw;

/// <summary>
/// Skill 选择结果：分为索引（Level 0，所有 skill 的轻量索引）和正文（Level 1，命中的 skill body）。
/// </summary>
public sealed class SkillSelectionResult
{
    /// <summary>所有出现在索引中的 skill（包含未命中 body 的）。</summary>
    public required IReadOnlyList<SkillDefinition> AllSkills { get; init; }

    /// <summary>命中 body 的 skill（Level 1），其 Instructions 会被注入到 prompt。</summary>
    public required IReadOnlyList<SkillDefinition> BodySkills { get; init; }
}
