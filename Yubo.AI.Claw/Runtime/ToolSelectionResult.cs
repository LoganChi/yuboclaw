namespace Yubo.AI.Claw;

public sealed class ToolSelectionResult
{
    public required IReadOnlyList<ITool> VisibleTools { get; init; }
    public required IReadOnlyList<TurnContextDecision> Decisions { get; init; }
}
