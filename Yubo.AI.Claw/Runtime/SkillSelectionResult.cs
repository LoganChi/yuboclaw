namespace Yubo.AI.Claw;

public sealed class SkillSelectionResult
{
    public required IReadOnlyList<SkillDefinition> AllSkills { get; init; }
    public required IReadOnlyList<SkillDefinition> BodySkills { get; init; }
    public required IReadOnlyList<TurnContextDecision> Decisions { get; init; }
}
