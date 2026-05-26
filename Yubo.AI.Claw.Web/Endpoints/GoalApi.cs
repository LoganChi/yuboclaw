using Yubo.AI.Claw;

namespace Yubo.AI.Claw.Web.Endpoints;

public static class GoalApiEndpoints
{
    public static void MapGoalApi(this WebApplication app, GoalStore goalStore)
    {
        app.MapGet("/api/goal/{sessionId}", async (string sessionId) =>
        {
            var goal = await goalStore.LoadAsync(sessionId, CancellationToken.None);
            if (goal is null)
                return Results.NotFound();

            return Results.Ok(new
            {
                goal.Id,
                goal.Description,
                goal.State,
                goal.Summary,
                TurnCount = goal.Budget.TurnCount,
                ConsumedTokens = goal.Budget.ConsumedTokens,
                BudgetTokens = goal.Budget.TotalBudgetTokens,
                goal.CreatedAt,
                goal.UpdatedAt
            });
        });

        app.MapPost("/api/goal/{sessionId}/pause", async (string sessionId) =>
        {
            var goal = await goalStore.LoadAsync(sessionId, CancellationToken.None);
            if (goal is null)
                return Results.NotFound("No goal found.");

            if (goal.State != GoalState.Active)
                return Results.BadRequest($"Cannot pause goal in state {goal.State}.");

            lock (goal) { goal.State = GoalState.Paused; }
            await goalStore.SaveAsync(goal, CancellationToken.None);
            return Results.Ok(new { goal.State });
        });

        app.MapPost("/api/goal/{sessionId}/resume", async (string sessionId) =>
        {
            var goal = await goalStore.LoadAsync(sessionId, CancellationToken.None);
            if (goal is null)
                return Results.NotFound("No goal found.");

            if (goal.State != GoalState.Paused && goal.State != GoalState.Blocked)
                return Results.BadRequest($"Cannot resume goal in state {goal.State}.");

            lock (goal)
            {
                goal.State = GoalState.Active;
                goal.RecentFailureSignatures.Clear();
            }
            await goalStore.SaveAsync(goal, CancellationToken.None);
            return Results.Ok(new { goal.State });
        });
    }
}
