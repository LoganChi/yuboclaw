namespace Yubo.AI.Claw;

public sealed class TurnContextPlanSnapshot
{
    public string AppliedProfileId { get; init; } = "";
    public string Message { get; init; } = "";
    public string? GoalDescription { get; init; }
    public string? SessionPromptNote { get; init; }
    public IReadOnlyList<string> RecentActivatedSkills { get; init; } = [];
    public IReadOnlyList<string> RecentActivatedTools { get; init; } = [];
    public IReadOnlyList<string> RecentActivatedMcpCapabilities { get; init; } = [];
    public IReadOnlyList<string> PromptModules { get; init; } = [];
    public IReadOnlyList<string> IndexedSkills { get; init; } = [];
    public IReadOnlyList<string> ExpandedSkills { get; init; } = [];
    public IReadOnlyList<string> VisibleTools { get; init; } = [];
    public IReadOnlyList<string> McpCapabilities { get; init; } = [];
    public IReadOnlyList<string> ActivatedCapabilities { get; init; } = [];
    public IReadOnlyList<TurnContextDecision> Decisions { get; init; } = [];
    public ContextBudgetReport? BudgetReport { get; init; }

    public static TurnContextPlanSnapshot FromPlan(TurnContextPlan plan)
    {
        return new TurnContextPlanSnapshot
        {
            AppliedProfileId = plan.AppliedProfileId,
            Message = plan.Request.Message,
            GoalDescription = plan.Request.GoalDescription,
            SessionPromptNote = plan.Request.SessionPromptNote,
            RecentActivatedSkills = plan.Request.RecentActivatedSkills.ToList(),
            RecentActivatedTools = plan.Request.RecentActivatedTools.ToList(),
            RecentActivatedMcpCapabilities = plan.Request.RecentActivatedMcpCapabilities.ToList(),
            PromptModules = plan.PromptModules.Select(m => m.Name).ToList(),
            IndexedSkills = plan.IndexedSkills.Select(s => s.Name).ToList(),
            ExpandedSkills = plan.Skills.Select(s => s.Name).ToList(),
            VisibleTools = plan.VisibleTools.Select(t => t.Name).ToList(),
            McpCapabilities = plan.McpCapabilities.Select(c => c.Name).ToList(),
            ActivatedCapabilities = plan.ActivatedCapabilities.Select(c => c.Id).ToList(),
            Decisions = plan.Decisions.ToList(),
            BudgetReport = plan.BudgetReport
        };
    }
}
