namespace Yubo.AI.Claw;

public sealed class PromptModuleSelectionResult
{
    public required IReadOnlyList<PromptModuleDefinition> PromptModules { get; init; }
    public required IReadOnlyList<TurnContextDecision> Decisions { get; init; }
}
