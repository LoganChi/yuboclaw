using System.Text.Json;
using Yubo.AI.Claw;

namespace Yubo.AI.Claw.Web.Endpoints;

public static class ChatStreamEndpoints
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public static void MapChatStream(
        this WebApplication app,
        TurnContextRuntimeFactory runtimeFactory,
        GoalStore goalStore,
        SessionManager sessionManager,
        RolloutStore rolloutStore)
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
            var session = await sessionManager.GetOrCreateAsync(sessionId, "web", sessionId, ctx.RequestAborted);

            if (!string.IsNullOrWhiteSpace(req.ProfileId) || req.SessionPromptNote is not null)
                session.SetPromptBinding(req.ProfileId, req.SessionPromptNote);

            ctx.Response.ContentType = "text/event-stream";
            ctx.Response.Headers.CacheControl = "no-cache";
            ctx.Response.Headers.Connection = "keep-alive";

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
            cts.CancelAfter(TimeSpan.FromMinutes(5));

            var rolloutWriter = rolloutStore.GetOrCreateWriter(session.Id);

            try
            {
                var existingGoal = await goalStore.LoadAsync(session.Id, cts.Token);
                var execution = await runtimeFactory.CreateAsync(session, req.Message, existingGoal, cts.Token);
                execution.Runtime.SetRolloutWriter(rolloutWriter);
                UpdateRecentCapabilities(session, execution.Plan);
                EnqueueTurnContext(rolloutWriter, session, execution.Plan, existingGoal);

                if (existingGoal is not null && existingGoal.State == GoalState.Active)
                {
                    await WriteEventAsync(ctx,
                        AgentStreamEvent.GoalStarted(existingGoal.Id, existingGoal.Description), cts.Token);

                    await foreach (var evt in execution.TurnEngine.RunStreamingAsync(
                        session, req.Message, existingGoal, cts.Token,
                        approvalCallback: (_, _, _) => new ValueTask<bool>(true)))
                    {
                        await WriteEventAsync(ctx, evt with { GoalId = existingGoal.Id }, cts.Token);
                    }

                    await TryEmitGoalCompletedAsync(ctx, goalStore, session.Id, cts.Token);
                }
                else
                {
                    var goalCreated = false;
                    await foreach (var evt in execution.Runtime.RunStreamingAsync(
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

                        await WriteEventAsync(ctx, evt, cts.Token);
                    }

                    execution.Runtime.SetRolloutWriter(null);

                    if (goalCreated)
                    {
                        var newGoal = await goalStore.LoadAsync(session.Id, cts.Token);
                        if (newGoal is not null && newGoal.State == GoalState.Active)
                        {
                            await WriteEventAsync(ctx,
                                AgentStreamEvent.GoalStarted(newGoal.Id, newGoal.Description), cts.Token);

                            const string continueMessage = "继续执行目标";
                            var goalExecution = await runtimeFactory.CreateAsync(session, continueMessage, newGoal, cts.Token);
                            goalExecution.Runtime.SetRolloutWriter(rolloutWriter);
                            UpdateRecentCapabilities(session, goalExecution.Plan);
                            EnqueueTurnContext(rolloutWriter, session, goalExecution.Plan, newGoal);

                            await foreach (var evt in goalExecution.TurnEngine.RunStreamingAsync(
                                session, continueMessage, newGoal, cts.Token,
                                approvalCallback: (_, _, _) => new ValueTask<bool>(true)))
                            {
                                await WriteEventAsync(ctx, evt with { GoalId = newGoal.Id }, cts.Token);
                            }

                            goalExecution.Runtime.SetRolloutWriter(null);

                            await TryEmitGoalCompletedAsync(ctx, goalStore, session.Id, cts.Token);
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                try { await sessionManager.SaveAsync(session, ctx.RequestAborted); }
                catch (OperationCanceledException) { }
                catch (Exception ex) { Console.WriteLine($"[ChatStream] save session failed: {ex.Message}"); }

                try { await rolloutWriter.FlushAsync(ctx.RequestAborted); }
                catch (OperationCanceledException) { }
                catch (Exception ex) { Console.WriteLine($"[ChatStream] flush rollout failed: {ex.Message}"); }
            }
        });
    }

    private static void EnqueueTurnContext(
        RolloutWriter rolloutWriter,
        Session session,
        TurnContextPlan plan,
        Goal? goal)
    {
        rolloutWriter.Enqueue(new TurnContextItem
        {
            TurnNumber = goal?.Budget.TurnCount ?? 0,
            GoalId = goal?.Id,
            TotalInputTokens = session.TotalInputTokens,
            TotalOutputTokens = session.TotalOutputTokens,
            ContextTokens = session.LastKnownContextTokens,
            Plan = TurnContextPlanSnapshot.FromPlan(plan)
        });
    }

    private static void UpdateRecentCapabilities(Session session, TurnContextPlan plan)
    {
        session.SetRecentActivatedSkills(plan.Skills.Select(skill => skill.Name));
        session.SetRecentActivatedTools(plan.VisibleTools.Select(tool => tool.Name));
        session.SetRecentActivatedMcpCapabilities(plan.McpCapabilities.Select(capability => capability.Name));
    }

    /// <summary>
    /// 在 TurnEngine 执行结束后检查 Goal 状态；若已真正结束（Complete/Blocked/BudgetLimited），
    /// 下发 goal_completed 事件让前端把任务容器标记为终态。本轮 SSE 流结束但 Goal 仍 Active 时不发。
    /// </summary>
    private static async Task TryEmitGoalCompletedAsync(
        HttpContext ctx, GoalStore goalStore, string sessionId, CancellationToken ct)
    {
        try
        {
            var goal = await goalStore.LoadAsync(sessionId, ct);
            if (goal is not null && goal.State is GoalState.Complete or GoalState.Blocked or GoalState.BudgetLimited)
            {
                await WriteEventAsync(ctx,
                    AgentStreamEvent.GoalCompleted(goal.Id, goal.State.ToString()), ct);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Console.WriteLine($"[ChatStream] emit goal_completed failed: {ex.Message}");
        }
    }

    private static async Task WriteEventAsync(HttpContext ctx, AgentStreamEvent evt, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(evt);
        await ctx.Response.WriteAsync($"data: {json}\n\n", ct);
        await ctx.Response.Body.FlushAsync(ct);
    }
}

public sealed record ChatRequest(
    string? Message,
    string? SessionId,
    string? ProfileId = null,
    string? SessionPromptNote = null);
