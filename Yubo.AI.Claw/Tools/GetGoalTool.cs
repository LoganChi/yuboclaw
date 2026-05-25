namespace Yubo.AI.Claw;

/// <summary>
/// 查询当前 Session 的 Goal 状态和进度。
/// </summary>
public sealed class GetGoalTool : IToolWithContext
{
    private readonly GoalStore _store;

    public GetGoalTool(GoalStore store) => _store = store;

    public string Name => "get_goal";
    public ToolExposure Exposure => ToolExposure.OnDemand;
    public string Description =>
        "Get the current goal status, progress, and budget consumption.";

    public string ParameterSchema => """
        {
            "type": "object",
            "properties": {}
        }
        """;

    public ValueTask<string> ExecuteAsync(string argumentsJson, CancellationToken ct)
        => new(ToolJson.Error("get_goal requires execution context."));

    public async ValueTask<string> ExecuteAsync(string argumentsJson, ToolExecutionContext context, CancellationToken ct)
    {
        var goal = await _store.LoadAsync(context.Session.Id, ct);
        if (goal is null)
            return ToolJson.Serialize(new { hasGoal = false, message = "No active goal for this session." });

        return ToolJson.Serialize(new
        {
            hasGoal = true,
            goal.Id,
            goal.Description,
            goal.State,
            goal.Summary,
            TurnCount = goal.Budget.TurnCount,
            ConsumedTokens = goal.Budget.ConsumedTokens,
            BudgetTokens = goal.Budget.TotalBudgetTokens,
            BudgetExceeded = goal.Budget.IsBudgetExceeded,
            WallClockExceeded = goal.Budget.IsWallClockExceeded,
            CreatedAt = goal.CreatedAt,
            UpdatedAt = goal.UpdatedAt
        });
    }
}
