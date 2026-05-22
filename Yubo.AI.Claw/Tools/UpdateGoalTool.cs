using System.Text.Json;

namespace Yubo.AI.Claw;

/// <summary>
/// 更新 Goal 状态。AI 通过此工具声明目标完成或报告阻塞。
/// paused/active 状态转换由用户（外部 API）触发，不由 AI 调用此工具触发。
/// </summary>
public sealed class UpdateGoalTool : IToolWithContext
{
    private readonly GoalStore _store;

    public UpdateGoalTool(GoalStore store) => _store = store;

    public string Name => "update_goal";
    public string Description =>
        "Update the goal status. Use 'complete' when the goal is fully accomplished. " +
        "Use 'blocked' when stuck and unable to proceed. " +
        "Include a summary of progress or reason for the status change.";

    public string ParameterSchema => """
        {
            "type": "object",
            "properties": {
                "status": {
                    "type": "string",
                    "enum": ["complete", "blocked"],
                    "description": "New status: complete = goal done, blocked = stuck"
                },
                "summary": {
                    "type": "string",
                    "description": "Progress summary or reason for status change"
                }
            },
            "required": ["status"]
        }
        """;

    public ValueTask<string> ExecuteAsync(string argumentsJson, CancellationToken ct)
        => new(ToolJson.Error("update_goal requires execution context."));

    public async ValueTask<string> ExecuteAsync(string argumentsJson, ToolExecutionContext context, CancellationToken ct)
    {
        var goal = await _store.LoadAsync(context.Session.Id, ct);
        if (goal is null)
            return ToolJson.Error("No goal found for this session.");

        string? status = null;
        string? summary = null;
        try
        {
            using var doc = JsonDocument.Parse(argumentsJson);
            status = doc.RootElement.GetString("status");
            summary = doc.RootElement.GetString("summary");
        }
        catch (JsonException)
        {
            return ToolJson.Error("Invalid arguments format.");
        }

        if (string.IsNullOrWhiteSpace(status))
            return ToolJson.Error("'status' is required.");

        var newState = status switch
        {
            "complete" => GoalState.Complete,
            "blocked" => GoalState.Blocked,
            _ => (GoalState?)null
        };

        if (newState is null)
            return ToolJson.Error($"Invalid status '{status}'. Supported: complete, blocked");

        var oldState = goal.State;
        lock (goal)
        {
            goal.State = newState.Value;
            goal.Summary = summary;
        }

        await _store.SaveAsync(goal, ct);

        return ToolJson.Serialize(new
        {
            goal.Id,
            PreviousState = oldState,
            NewState = goal.State,
            goal.Summary,
            TurnCount = goal.Budget.TurnCount,
            ConsumedTokens = goal.Budget.ConsumedTokens
        });
    }
}
