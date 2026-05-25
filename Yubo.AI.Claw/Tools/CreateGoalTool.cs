using System.Text.Json;

namespace Yubo.AI.Claw;

/// <summary>
/// 创建长期目标。AI 调用此工具进入 Goal 模式，激活 Turn 自动续期机制。
/// 每个 Session 同时只能有一个 Goal。
/// </summary>
public sealed class CreateGoalTool : IToolWithContext
{
    private readonly GoalStore _store;
    private readonly GoalConfig _config;

    public CreateGoalTool(GoalStore store, GoalConfig config)
    {
        _store = store;
        _config = config;
    }

    public string Name => "create_goal";
    public ToolExposure Exposure => ToolExposure.OnDemand;
    public string Description =>
        "Create a long-running goal that activates Goal mode. " +
        "The AI will automatically continue working across turns until the goal is complete. " +
        "Only one goal per session. If a goal already exists, returns its current state.";

    public string ParameterSchema => """
        {
            "type": "object",
            "properties": {
                "description": {
                    "type": "string",
                    "description": "What needs to be accomplished"
                },
                "budget_tokens": {
                    "type": "integer",
                    "description": "Optional token budget limit (null = unlimited)"
                }
            },
            "required": ["description"]
        }
        """;

    public ValueTask<string> ExecuteAsync(string argumentsJson, CancellationToken ct)
        => new(ToolJson.Error("create_goal requires execution context."));

    public async ValueTask<string> ExecuteAsync(string argumentsJson, ToolExecutionContext context, CancellationToken ct)
    {
        // 检查是否已有 Goal
        var existing = await _store.LoadAsync(context.Session.Id, ct);
        if (existing is not null)
        {
            // 已完成的 Goal 自动清理，允许创建新的
            if (existing.State is GoalState.Complete or GoalState.BudgetLimited)
            {
                await _store.DeleteAsync(context.Session.Id, ct);
            }
            else
            {
                return ToolJson.Serialize(new
                {
                    existing.Id,
                    existing.Description,
                    existing.State,
                    TurnCount = existing.Budget.TurnCount,
                    ConsumedTokens = existing.Budget.ConsumedTokens,
                    message = "Goal already exists for this session."
                });
            }
        }

        // 解析参数
        string? description = null;
        int? budgetTokens = null;
        try
        {
            using var doc = JsonDocument.Parse(argumentsJson);
            description = doc.RootElement.GetString("description");
            budgetTokens = doc.RootElement.GetInt("budget_tokens");
        }
        catch (JsonException)
        {
            return ToolJson.Error("Invalid arguments format.");
        }

        if (string.IsNullOrWhiteSpace(description))
            return ToolJson.Error("'description' is required.");

        // 创建 Goal
        var goal = new Goal
        {
            SessionId = context.Session.Id,
            Description = description,
            Budget = new GoalBudget
            {
                TotalBudgetTokens = budgetTokens ?? _config.DefaultBudgetTokens
            }
        };

        await _store.SaveAsync(goal, ct);

        return ToolJson.Serialize(new
        {
            goal.Id,
            goal.Description,
            goal.State,
            BudgetTokens = goal.Budget.TotalBudgetTokens,
            message = "Goal created. Goal mode activated."
        });
    }
}
