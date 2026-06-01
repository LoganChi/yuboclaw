namespace Yubo.AI.Claw;

public sealed class PromptAssemblyPreview
{
    public required string ProfileId { get; init; }
    public required string ProfileName { get; init; }
    public required string FinalSystemPrompt { get; init; }
    public required IReadOnlyList<string> ActiveModules { get; init; }
    public required IReadOnlyList<string> ActiveSkills { get; init; }
    public required IReadOnlyList<string> ActiveTools { get; init; }
    public required ContextBudgetReport BudgetReport { get; init; }
}
