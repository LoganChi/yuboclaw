using System.Text.Json;
using Yubo.AI.Claw;

namespace Yubo.AI.Claw.Web.Endpoints;

public static class SessionApiEndpoints
{
    public static void MapSessionApi(this WebApplication app,
        SessionManager sessionManager,
        List<ITool> tools,
        GoalStore goalStore)
    {
        app.MapGet("/api/sessions", async (CancellationToken ct) =>
        {
            var ids = await sessionManager.ListAllSessionIdsAsync(ct);
            var result = new List<object>();
            foreach (var id in ids)
            {
                var session = await sessionManager.TryLoadAsync(id, ct);
                var title = session?.Title;
                if (string.IsNullOrEmpty(title) && session is not null)
                {
                    var firstUserMsg = session.History.FirstOrDefault(t => t.Role == "user")?.Content;
                    if (!string.IsNullOrEmpty(firstUserMsg))
                    {
                        var oneLine = firstUserMsg.Split('\n')[0].Trim();
                        title = oneLine.Length <= 50 ? oneLine : oneLine[..50] + "...";
                    }
                }

                result.Add(new { Id = id, Title = title ?? "", Turns = session?.History.Count ?? 0 });
            }

            return result;
        });

        app.MapGet("/api/sessions/{id}/history", async (string id, CancellationToken ct) =>
        {
            var session = await sessionManager.TryLoadAsync(id, ct);
            if (session is null)
                return Results.NotFound(new { Error = "Session not found" });

            var history = session.History.Select(t => new
            {
                t.Role,
                t.Content,
                Timestamp = t.Timestamp.ToUnixTimeMilliseconds()
            }).ToList();

            return Results.Ok(history);
        });

        app.MapGet("/api/sessions/{id}/turn-context", async (string id, int? limit, CancellationToken ct) =>
        {
            var session = await sessionManager.TryLoadAsync(id, ct);
            if (session is null)
                return Results.NotFound(new { Error = "Session not found" });

            var rolloutItems = await sessionManager.ReadRolloutAsync(id, ct);
            var snapshots = rolloutItems
                .OfType<TurnContextItem>()
                .Where(item => item.Plan is not null)
                .Select(item => new
                {
                    Timestamp = item.Timestamp.ToUnixTimeMilliseconds(),
                    item.TurnNumber,
                    item.GoalId,
                    item.TotalInputTokens,
                    item.TotalOutputTokens,
                    item.ContextTokens,
                    Plan = item.Plan
                })
                .ToList();

            var take = limit.GetValueOrDefault(10);
            if (take > 0 && snapshots.Count > take)
                snapshots = snapshots.TakeLast(take).ToList();

            return Results.Ok(new
            {
                SessionId = id,
                Count = snapshots.Count,
                Items = snapshots
            });
        });

        app.MapPatch("/api/sessions/{id}/title", async (HttpContext ctx, string id, CancellationToken ct) =>
        {
            using var reader = new StreamReader(ctx.Request.Body);
            var body = await reader.ReadToEndAsync(ct);
            var patch = JsonSerializer.Deserialize<TitlePatch>(body, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (patch is null || string.IsNullOrWhiteSpace(patch.Title))
                return Results.BadRequest(new { Error = "Title is required" });

            var session = await sessionManager.TryLoadAsync(id, ct);
            if (session is null)
                return Results.NotFound(new { Error = "Session not found" });

            session.SetTitle(patch.Title.Trim());
            await sessionManager.SaveAsync(session, ct);
            return Results.Ok(new { session.Id, session.Title });
        });

        app.MapDelete("/api/sessions/{id}", async (string id, CancellationToken ct) =>
        {
            await sessionManager.DeleteAsync(id, ct);
            return Results.Ok();
        });

        app.MapGet("/api/sessions/{id}/stats", (string id) =>
        {
            var session = sessionManager.TryGetCached(id);
            if (session is null)
                return Results.NotFound();

            return Results.Ok(new
            {
                session.Id,
                session.Title,
                session.TotalInputTokens,
                session.TotalOutputTokens,
                HistoryCount = session.History.Count
            });
        });

        app.MapGet("/api/tools", () => tools.Select(t => new { t.Name, t.Description }).ToList());

        app.MapGet("/api/sessions/{id}/recovery", async (string id, CancellationToken ct) =>
        {
            var session = await sessionManager.TryLoadAsync(id, ct);
            if (session is null)
                return Results.NotFound(new { Error = "Session not found" });

            Goal? goal = null;
            try
            {
                goal = await goalStore.LoadAsync(session.Id, ct);
            }
            catch
            {
            }

            var hasActiveGoal = goal is not null && goal.State == GoalState.Active;

            return Results.Ok(new
            {
                SessionId = id,
                HasActiveGoal = hasActiveGoal,
                GoalDescription = goal?.Description,
                GoalTurnCount = goal?.Budget?.TurnCount,
                HistoryCount = session.History.Count
            });
        });
    }

    private record TitlePatch(string? Title);
}
