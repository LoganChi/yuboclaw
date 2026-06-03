namespace Yubo.AI.Claw;

public sealed class TurnContextPlan
{
    public required TurnContextRequest Request { get; init; }
    public required CapabilityCatalog Catalog { get; init; }
    public required IReadOnlyList<PromptModuleDefinition> PromptModules { get; init; }
    public required IReadOnlyList<SkillDefinition> IndexedSkills { get; init; }
    public required IReadOnlyList<SkillDefinition> Skills { get; init; }
    public required IReadOnlyList<ITool> VisibleTools { get; init; }
    public required IReadOnlyList<CapabilityDescriptor> McpCapabilities { get; init; }
    public required IReadOnlyList<CapabilityDescriptor> ActivatedCapabilities { get; init; }
    public required IReadOnlyList<TurnContextDecision> Decisions { get; init; }
    public required string SystemPrompt { get; init; }
    public required ContextBudgetReport BudgetReport { get; init; }
    public string AppliedProfileId { get; init; } = "";
}

public sealed class TurnContextDecision
{
    public required string Category { get; init; }
    public required string Target { get; init; }
    public required string Action { get; init; }
    public required string Reason { get; init; }
}
