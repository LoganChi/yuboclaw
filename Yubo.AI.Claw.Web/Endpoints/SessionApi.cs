using Yubo.AI.Claw;

namespace Yubo.AI.Claw.Web.Endpoints;

public static class SessionApiEndpoints
{
    public static void MapSessionApi(this WebApplication app,
        SessionManager sessionManager,
        List<ITool> tools)
    {
        // 获取所有 Session（缓存 + 持久化）
        app.MapGet("/api/sessions", async (CancellationToken ct) =>
        {
            var ids = await sessionManager.ListAllSessionIdsAsync(ct);
            var result = new List<object>();
            foreach (var id in ids)
            {
                var session = await sessionManager.TryLoadAsync(id, ct);
                result.Add(new { Id = id, Turns = session?.History.Count ?? 0 });
            }
            return result;
        });

        // 获取 Session 历史消息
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
                session.TotalInputTokens,
                session.TotalOutputTokens,
                HistoryCount = session.History.Count
            });
        });

        app.MapGet("/api/tools", () => tools.Select(t => new { t.Name, t.Description }).ToList());
    }
}
