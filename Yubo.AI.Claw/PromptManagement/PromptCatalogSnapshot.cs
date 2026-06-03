namespace Yubo.AI.Claw;

public sealed class PromptCatalogSnapshot
{
    public required string BasePrompt { get; init; }
    public required IReadOnlyList<PromptModuleDefinition> PromptModules { get; init; }
    public required IReadOnlyList<SkillDefinition> Skills { get; init; }
    public required IReadOnlyList<CapabilityDescriptor> Tools { get; init; }
    public required IReadOnlyList<CapabilityDescriptor> McpTools { get; init; }
    public required IReadOnlyList<CapabilityDescriptor> McpCapabilities { get; init; }
}
