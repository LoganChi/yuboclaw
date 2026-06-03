namespace Yubo.AI.Claw;

public sealed class McpSelectionResult
{
    public required IReadOnlyList<CapabilityDescriptor> Capabilities { get; init; }
    public required IReadOnlyList<TurnContextDecision> Decisions { get; init; }
}
