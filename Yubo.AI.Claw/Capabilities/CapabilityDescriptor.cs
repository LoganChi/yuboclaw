namespace Yubo.AI.Claw;

public sealed class CapabilityDescriptor
{
    public required string Id { get; init; }
    public required CapabilityKind Kind { get; init; }
    public required string Name { get; init; }
    public string Description { get; init; } = "";
    public string[] Tags { get; init; } = [];
    public string[] Triggers { get; init; } = [];
    public CapabilityVisibility Visibility { get; init; } = CapabilityVisibility.OnDemand;
    public CapabilityRequirement Requirements { get; init; } = new();
    public string? Source { get; init; }
    public int Priority { get; init; }
    public int EstimatedPromptTokens { get; init; }
}
