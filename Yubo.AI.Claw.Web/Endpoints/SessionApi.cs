using System.Collections.Concurrent;
using Yubo.AI.Claw;

namespace Yubo.AI.Claw.Web.Endpoints;

public static class SessionApiEndpoints
{
    public static void MapSessionApi(this WebApplication app,
        ConcurrentDictionary<string, Session> sessions,
        List<ITool> tools)
    {
        app.MapGet("/api/sessions", () =>
            sessions.Select(kvp => new { Id = kvp.Key, Turns = kvp.Value.History.Count }).ToList());

        app.MapDelete("/api/sessions/{id}", (string id) =>
        {
            sessions.TryRemove(id, out _);
            return Results.Ok();
        });

        app.MapGet("/api/sessions/{id}/stats", (string id) =>
        {
            if (!sessions.TryGetValue(id, out var session))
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
