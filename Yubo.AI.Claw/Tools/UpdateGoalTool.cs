using System.Text.Json;

namespace Yubo.AI.Claw;

/// <summary>
/// 更新 Goal 状态。AI 通过此工具声明目标完成或报告阻塞。
/// paused/active 状态转换由用户（外部 API）触发，不由 AI 调用此工具触发。
///
/// 完成验证：status=complete 时要求 completion_evidence，增加模型"偷懒"的摩擦力。
/// 阻塞验证：利用 Goal.RecentFailureSignatures 进行阈值检测。
/// </summary>
public sealed class UpdateGoalTool : IToolWithContext
{
    private readonly GoalStore _store;

    public UpdateGoalTool(GoalStore store, GoalConfig config)
    {
        _store = store;
        // GoalConfig 保留为参数以便后续增加 blocked 阈值验证
    }

    public string Name => "update_goal";
    public ToolExposure Exposure => ToolExposure.OnDemand;
    public string Description =>
        "Update the goal status. Use 'complete' when the goal is fully accomplished — " +
        "you MUST provide completion_evidence listing specific files, test results, or command outputs. " +
        "Use 'blocked' when stuck and unable to proceed after exhausting alternatives.";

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
                },
                "completion_evidence": {
                    "type": "string",
                    "description": "Required when status='complete'. Bullet-point evidence that the goal is fully achieved. Each item must reference a specific file, test result, or command output. Do NOT set complete without filling this."
                },
                "blocked_reason": {
                    "type": "string",
                    "description": "Required when status='blocked'. Describe what you are stuck on and what alternatives you have already tried."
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
        string? completionEvidence = null;
        string? blockedReason = null;
        try
        {
            using var doc = JsonDocument.Parse(argumentsJson);
            status = doc.RootElement.GetString("status");
            summary = doc.RootElement.GetString("summary");
            completionEvidence = doc.RootElement.GetString("completion_evidence");
            blockedReason = doc.RootElement.GetString("blocked_reason");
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

        // ── 完成验证：必须有证据 ──────────────────────────
        if (newState == GoalState.Complete && string.IsNullOrWhiteSpace(completionEvidence))
        {
            return ToolJson.Error(
                "Completion evidence is REQUIRED when marking complete. " +
                "Please run relevant tests/commands first and provide specific evidence " +
                "(file paths, test results, command outputs) before calling update_goal again.");
        }

        // ── 阻塞验证：要求说明原因 ────────────────────────
        if (newState == GoalState.Blocked && string.IsNullOrWhiteSpace(blockedReason))
        {
            return ToolJson.Error(
                "Blocked reason is REQUIRED. Describe what you are stuck on and " +
                "what alternatives you have already tried.");
        }

        var oldState = goal.State;
        lock (goal)
        {
            goal.State = newState.Value;

            if (newState == GoalState.Complete)
            {
                // 把证据合并到 summary 中，方便后续查看
                goal.Summary = string.IsNullOrEmpty(summary)
                    ? completionEvidence
                    : $"{summary}\n\nEvidence:\n{completionEvidence}";
            }
            else
            {
                goal.Summary = blockedReason ?? summary;
            }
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
