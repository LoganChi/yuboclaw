using System.Collections.Concurrent;
using System.Text.Json;
using Yubo.AI.Claw;

namespace Yubo.AI.Claw.Web.Endpoints;

public static class ChatStreamEndpoints
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public static void MapChatStream(this WebApplication app,
        AgentRuntime runtime,
        TurnEngine turnEngine,
        GoalStore goalStore,
        ConcurrentDictionary<string, Session> sessions)
    {
        app.MapPost("/api/chat/stream", async (HttpContext ctx) =>
        {
            using var reader = new StreamReader(ctx.Request.Body);
            var body = await reader.ReadToEndAsync(ctx.RequestAborted);
            var req = JsonSerializer.Deserialize<ChatRequest>(body, JsonOptions);

            if (req is null || string.IsNullOrWhiteSpace(req.Message))
            {
                ctx.Response.StatusCode = 400;
                return;
            }

            var sessionId = req.SessionId ?? Guid.NewGuid().ToString("N");
            var session = sessions.GetOrAdd(sessionId, id => new Session("web", id));

            ctx.Response.ContentType = "text/event-stream";
            ctx.Response.Headers.CacheControl = "no-cache";
            ctx.Response.Headers.Connection = "keep-alive";

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
            cts.CancelAfter(TimeSpan.FromMinutes(5));

            try
            {
                var existingGoal = await goalStore.LoadAsync(session.Id, cts.Token);

                if (existingGoal is not null && existingGoal.State == GoalState.Active)
                {
                    await foreach (var evt in turnEngine.RunStreamingAsync(
                        session, req.Message, existingGoal, cts.Token,
                        approvalCallback: (_, _, _) => new ValueTask<bool>(true)))
                    {
                        var json = JsonSerializer.Serialize(evt);
                        await ctx.Response.WriteAsync($"data: {json}\n\n", cts.Token);
                        await ctx.Response.Body.FlushAsync(cts.Token);
                    }
                }
                else
                {
                    var goalCreated = false;
                    await foreach (var evt in runtime.RunStreamingAsync(
                        session, req.Message, cts.Token,
                        approvalCallback: (_, _, _) => new ValueTask<bool>(true)))
                    {
                        if (evt.Type == "tool_completed" && evt.ToolName == "create_goal"
                            && evt.ResultStatus == "success")
                        {
                            goalCreated = true;
                        }

                        if (goalCreated && (evt.Type == "complete" || evt.Type == "limit_reached"))
                            continue;

                        var json = JsonSerializer.Serialize(evt);
                        await ctx.Response.WriteAsync($"data: {json}\n\n", cts.Token);
                        await ctx.Response.Body.FlushAsync(cts.Token);
                    }

                    if (goalCreated)
                    {
                        var newGoal = await goalStore.LoadAsync(session.Id, cts.Token);
                        if (newGoal is not null && newGoal.State == GoalState.Active)
                        {
                            await foreach (var evt in turnEngine.RunStreamingAsync(
                                session, "继续执行目标", newGoal, cts.Token,
                                approvalCallback: (_, _, _) => new ValueTask<bool>(true)))
                            {
                                var json = JsonSerializer.Serialize(evt);
                                await ctx.Response.WriteAsync($"data: {json}\n\n", cts.Token);
                                await ctx.Response.Body.FlushAsync(cts.Token);
                            }
                        }
                    }
                }
            }
            catch (OperationCanceledException) { }
        });
    }
}

record ChatRequest(string? Message, string? SessionId);
