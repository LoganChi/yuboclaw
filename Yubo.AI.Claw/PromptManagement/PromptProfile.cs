namespace Yubo.AI.Claw;

public sealed class PromptProfile
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string Description { get; init; } = "";
    public string? BasePromptOverride { get; init; }
    public List<string> EnabledPromptModules { get; init; } = [];
    public List<string> DisabledPromptModules { get; init; } = [];
    public List<string> EnabledSkills { get; init; } = [];
    public List<string> DisabledSkills { get; init; } = [];
    public Dictionary<string, string> ToolExposureOverrides { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, bool> McpServerOverrides { get; init; } = new(StringComparer.Ordinal);
    public List<string> ModuleOrder { get; init; } = [];
    public string Notes { get; init; } = "";
    public long UpdatedAt { get; init; }
}
