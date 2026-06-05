using System.Text.Json;
using Yubo.AI.Claw;

namespace Yubo.AI.Claw.Web.Endpoints;

public static class ScheduledTaskApi
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = false
    };

    public static void MapScheduledTaskApi(
        this WebApplication app,
        ScheduledTaskStore store,
        SchedulerService scheduler)
    {
        var group = app.MapGroup("/api/schedule");

        // 列出所有任务
        group.MapGet("/", async (CancellationToken ct) =>
        {
            var tasks = await store.ListAllAsync(ct);
            return Results.Ok(tasks.Select(ToDto).ToArray());
        });

        // 查询单个任务
        group.MapGet("/{id}", async (string id, CancellationToken ct) =>
        {
            var task = await store.LoadAsync(id, ct);
            return task is null ? Results.NotFound() : Results.Ok(ToDto(task));
        });

        // 创建定时任务
        group.MapPost("/", async (HttpContext ctx, CancellationToken ct) =>
        {
            using var reader = new StreamReader(ctx.Request.Body);
            var body = await reader.ReadToEndAsync(ct);
            var req = JsonSerializer.Deserialize<CreateScheduleRequest>(body, JsonOpts);

            if (req is null || string.IsNullOrWhiteSpace(req.Name) || string.IsNullOrWhiteSpace(req.Prompt))
                return Results.BadRequest(new { error = "name and prompt are required." });

            if (!Enum.TryParse<ScheduleType>(req.ScheduleType, true, out var scheduleType))
                return Results.BadRequest(new { error = "schedule_type must be: interval, daily, weekly" });

            var schedule = new ScheduleConfig { Type = scheduleType };
            if (scheduleType == ScheduleType.Interval)
            {
                if (req.IntervalMinutes is null or < 1)
                    return Results.BadRequest(new { error = "interval_minutes must be >= 1" });
                schedule = schedule with { IntervalMinutes = req.IntervalMinutes };
            }
            else if (scheduleType == ScheduleType.Daily)
            {
                if (string.IsNullOrWhiteSpace(req.TimeOfDay))
                    return Results.BadRequest(new { error = "time_of_day is required for daily schedule" });
                schedule = schedule with { TimeOfDay = req.TimeOfDay };
            }
            else if (scheduleType == ScheduleType.Weekly)
            {
                if (string.IsNullOrWhiteSpace(req.TimeOfDay) || string.IsNullOrWhiteSpace(req.DayOfWeek))
                    return Results.BadRequest(new { error = "time_of_day and day_of_week are required for weekly schedule" });
                if (!Enum.TryParse<DayOfWeek>(req.DayOfWeek, true, out var dow))
                    return Results.BadRequest(new { error = "Invalid day_of_week" });
                schedule = schedule with { TimeOfDay = req.TimeOfDay, WeekDay = dow };
            }

            var now = DateTimeOffset.UtcNow;
            var taskId = Guid.NewGuid().ToString("N");
            var task = new ScheduledTask
            {
                Id = taskId,
                Name = req.Name,
                Prompt = req.Prompt,
                Schedule = schedule,
                SessionId = $"sched_{taskId}",
                Enabled = true,
                CreatedBy = "api",
                CreatedAt = now,
                NextRunAt = schedule.CalculateNextRun(now)
            };

            await store.SaveAsync(task, ct);
            return Results.Ok(ToDto(task));
        });

        // 更新任务
        group.MapPut("/{id}", async (string id, HttpContext ctx, CancellationToken ct) =>
        {
            var task = await store.LoadAsync(id, ct);
            if (task is null)
                return Results.NotFound();

            using var reader = new StreamReader(ctx.Request.Body);
            var body = await reader.ReadToEndAsync(ct);
            var req = JsonSerializer.Deserialize<UpdateScheduleRequest>(body, JsonOpts);

            if (req is null)
                return Results.BadRequest(new { error = "Invalid request body." });

            if (req.Name is not null) task.Name = req.Name;
            if (req.Prompt is not null) task.Prompt = req.Prompt;
            if (req.Enabled.HasValue) task.Enabled = req.Enabled.Value;

            // 如果更新了调度配置
            if (req.ScheduleType is not null && Enum.TryParse<ScheduleType>(req.ScheduleType, true, out var st))
            {
                var schedule = new ScheduleConfig { Type = st };
                if (st == ScheduleType.Interval)
                    schedule = schedule with { IntervalMinutes = req.IntervalMinutes ?? task.Schedule.IntervalMinutes };
                else if (st == ScheduleType.Daily)
                    schedule = schedule with { TimeOfDay = req.TimeOfDay ?? task.Schedule.TimeOfDay };
                else if (st == ScheduleType.Weekly)
                {
                    schedule = schedule with
                    {
                        TimeOfDay = req.TimeOfDay ?? task.Schedule.TimeOfDay,
                        WeekDay = req.DayOfWeek is not null && Enum.TryParse<DayOfWeek>(req.DayOfWeek, true, out var dow)
                            ? dow : task.Schedule.WeekDay
                    };
                }
                task.Schedule = schedule;
                if (task.Enabled)
                    task.NextRunAt = schedule.CalculateNextRun();
            }

            await store.SaveAsync(task, ct);
            return Results.Ok(ToDto(task));
        });

        // 删除任务
        group.MapDelete("/{id}", async (string id, CancellationToken ct) =>
        {
            var task = await store.LoadAsync(id, ct);
            if (task is null)
                return Results.NotFound();

            await store.DeleteAsync(id, ct);
            return Results.Ok(new { ok = true });
        });

        // 启用/禁用切换
        group.MapPost("/{id}/toggle", async (string id, CancellationToken ct) =>
        {
            var task = await store.LoadAsync(id, ct);
            if (task is null)
                return Results.NotFound();

            task.Enabled = !task.Enabled;
            if (task.Enabled)
                task.NextRunAt = task.Schedule.CalculateNextRun();

            await store.SaveAsync(task, ct);
            return Results.Ok(ToDto(task));
        });

        // 手动触发
        group.MapPost("/{id}/trigger", async (string id, CancellationToken ct) =>
        {
            var result = await scheduler.TriggerAsync(id, ct);
            return Results.Ok(new { ok = true, message = result });
        });
    }

    private static object ToDto(ScheduledTask task) => new
    {
        task.Id,
        task.Name,
        task.Prompt,
        Schedule = new
        {
            Type = task.Schedule.Type.ToString().ToLowerInvariant(),
            task.Schedule.IntervalMinutes,
            task.Schedule.TimeOfDay,
            DayOfWeek = task.Schedule.WeekDay?.ToString(),
            Description = task.Schedule.ToDescription()
        },
        task.SessionId,
        task.FeishuDocId,
        task.Enabled,
        task.CreatedBy,
        CreatedAt = task.CreatedAt.ToString("O"),
        UpdatedAt = task.UpdatedAt.ToString("O"),
        LastRunAt = task.LastRunAt?.ToString("O"),
        NextRunAt = task.NextRunAt?.ToString("O"),
        task.RunCount,
        LastOutput = task.LastOutput is not null && task.LastOutput.Length > 500
            ? task.LastOutput[..500] + "..." : task.LastOutput,
        task.LastError
    };
}

public sealed record CreateScheduleRequest(
    string? Name,
    string? Prompt,
    string? ScheduleType,
    string? TimeOfDay = null,
    int? IntervalMinutes = null,
    string? DayOfWeek = null);

public sealed record UpdateScheduleRequest(
    string? Name = null,
    string? Prompt = null,
    string? ScheduleType = null,
    string? TimeOfDay = null,
    int? IntervalMinutes = null,
    string? DayOfWeek = null,
    bool? Enabled = null);
