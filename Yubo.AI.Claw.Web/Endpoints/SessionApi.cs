using Yubo.AI.Claw;

namespace Yubo.AI.Claw.Web.Endpoints;

public static class SessionApiEndpoints
{
    public static void MapSessionApi(this WebApplication app,
        SessionManager sessionManager,
        List<ITool> tools)
    {
        app.MapGet("/api/sessions", () =>
            sessionManager.GetAllCached().Select(s => new { Id = s.Id, Turns = s.History.Count }).ToList());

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
