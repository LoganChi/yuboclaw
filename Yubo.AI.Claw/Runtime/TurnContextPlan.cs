namespace Yubo.AI.Claw;

public sealed class TurnContextPlan
{
    public required TurnContextRequest Request { get; init; }
    public required CapabilityCatalog Catalog { get; init; }
    public required IReadOnlyList<PromptModuleDefinition> PromptModules { get; init; }
    public required IReadOnlyList<SkillDefinition> Skills { get; init; }
    public required IReadOnlyList<ITool> VisibleTools { get; init; }
    public required IReadOnlyList<CapabilityDescriptor> ActivatedCapabilities { get; init; }
    public required string SystemPrompt { get; init; }
    public required ContextBudgetReport BudgetReport { get; init; }
    public string AppliedProfileId { get; init; } = "";
}
