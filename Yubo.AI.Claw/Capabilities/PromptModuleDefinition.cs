namespace Yubo.AI.Claw;

public sealed class PromptModuleDefinition
{
    public required string Name { get; init; }
    public required string Content { get; init; }
    public required string SourcePath { get; init; }
}
