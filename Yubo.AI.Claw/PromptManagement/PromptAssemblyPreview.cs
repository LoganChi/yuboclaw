namespace Yubo.AI.Claw;

public sealed class PromptAssemblyPreview
{
    public required string ProfileId { get; init; }
    public required string ProfileName { get; init; }
    public string? SessionId { get; init; }
    public GoalState? GoalState { get; init; }
    public string? GoalDescription { get; init; }
    public string? SessionPromptNote { get; init; }
    public string? WorkingDirectory { get; init; }
    public required IReadOnlyList<string> RecentUserMessages { get; init; }
    public required IReadOnlyList<string> RecentActivatedSkills { get; init; }
    public required IReadOnlyList<string> RecentActivatedTools { get; init; }
    public required IReadOnlyList<string> RecentActivatedMcpCapabilities { get; init; }
    public required string FinalSystemPrompt { get; init; }
    public required IReadOnlyList<string> ActiveModules { get; init; }
    public required IReadOnlyList<string> IndexedSkills { get; init; }
    public required IReadOnlyList<string> ActiveSkills { get; init; }
    public required IReadOnlyList<string> ActiveTools { get; init; }
    public required IReadOnlyList<string> ActiveMcpCapabilities { get; init; }
    public required IReadOnlyList<CapabilityDescriptor> ActiveMcpCapabilityDescriptors { get; init; }
    public required IReadOnlyList<TurnContextDecision> Decisions { get; init; }
    public required ContextBudgetReport BudgetReport { get; init; }
}
