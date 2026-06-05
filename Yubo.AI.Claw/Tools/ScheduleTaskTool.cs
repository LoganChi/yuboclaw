using System.Text.Json;

namespace Yubo.AI.Claw;

/// <summary>
/// 定时任务管理工具。AI 调用此工具创建/管理定时任务。
/// 用户在对话中说"每天早上9点查股票"，AI 自动调用此工具创建任务。
/// </summary>
public sealed class ScheduleTaskTool : IToolWithContext
{
    private readonly ScheduledTaskStore _store;
    private readonly TaskRegistry _taskRegistry;
    private readonly FeishuCliTool? _feishuCli;

    public ScheduleTaskTool(ScheduledTaskStore store, TaskRegistry taskRegistry, FeishuCliTool? feishuCli = null)
    {
        _store = store;
        _taskRegistry = taskRegistry;
        _feishuCli = feishuCli;
    }

    public string Name => "manage_scheduled_task";
    public ToolExposure Exposure => ToolExposure.Direct;
    public string Description =>
        "Create and manage scheduled/recurring tasks that run automatically at specified times. " +
        "Actions: 'create' creates a new task (returns task ID and Feishu doc link), " +
        "'list' shows all tasks, 'delete' removes a task, 'toggle' enables/disables a task, " +
        "'trigger' manually triggers a task execution. " +
        "The task will be executed by an AI agent with the given prompt at the scheduled time. " +
        "Results are written to an associated Feishu cloud document.";

    public string ParameterSchema => """
        {
            "type": "object",
            "properties": {
                "action": {
                    "type": "string",
                    "enum": ["create", "list", "delete", "toggle", "trigger"],
                    "description": "Operation to perform"
                },
                "name": {
                    "type": "string",
                    "description": "Task name (for create). Use a descriptive name like 'A股日报' or 'Server Health Check'."
                },
                "schedule_type": {
                    "type": "string",
                    "enum": ["interval", "daily", "weekly"],
                    "description": "Schedule type: 'interval' = every N minutes, 'daily' = every day at a time, 'weekly' = every week on a day"
                },
                "time_of_day": {
                    "type": "string",
                    "description": "Time of day in HH:mm format, e.g. '09:00'. Required for daily/weekly schedule types."
                },
                "interval_minutes": {
                    "type": "integer",
                    "description": "Interval in minutes. Required for interval schedule type."
                },
                "day_of_week": {
                    "type": "string",
                    "enum": ["Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday"],
                    "description": "Day of week for weekly schedule type."
                },
                "prompt": {
                    "type": "string",
                    "description": "The instruction for AI to execute each time the task runs. Be specific about what to do and what output format to produce."
                },
                "task_id": {
                    "type": "string",
                    "description": "Task ID (required for delete/toggle/trigger actions)"
                }
            },
            "required": ["action"]
        }
        """;

    public ValueTask<string> ExecuteAsync(string argumentsJson, CancellationToken ct)
        => new(ToolJson.Error("manage_scheduled_task requires execution context."));

    public async ValueTask<string> ExecuteAsync(string argumentsJson, ToolExecutionContext context, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
        var root = doc.RootElement;
        var action = root.GetString("action") ?? "";

        return action switch
        {
            "create" => await HandleCreateAsync(root, context, ct),
            "list" => await HandleListAsync(ct),
            "delete" => await HandleDeleteAsync(root, ct),
            "toggle" => await HandleToggleAsync(root, ct),
            "trigger" => await HandleTriggerAsync(root, context, ct),
            _ => ToolJson.Error($"Unknown action '{action}'. Supported: create, list, delete, toggle, trigger")
        };
    }

    private async ValueTask<string> HandleCreateAsync(JsonElement root, ToolExecutionContext context, CancellationToken ct)
    {
        var name = root.GetString("name") ?? "";
        var scheduleTypeStr = root.GetString("schedule_type") ?? "";
        var timeOfDay = root.GetString("time_of_day");
        var intervalMinutes = root.GetInt("interval_minutes");
        var dayOfWeekStr = root.GetString("day_of_week");
        var prompt = root.GetString("prompt") ?? "";

        if (string.IsNullOrWhiteSpace(name))
            return ToolJson.Error("'name' is required for creating a task.");
        if (string.IsNullOrWhiteSpace(prompt))
            return ToolJson.Error("'prompt' is required for creating a task.");
        if (!Enum.TryParse<ScheduleType>(scheduleTypeStr, true, out var scheduleType))
            return ToolJson.Error($"Invalid schedule_type '{scheduleTypeStr}'. Use: interval, daily, weekly.");

        // 构建调度配置
        var scheduleConfig = new ScheduleConfig { Type = scheduleType };

        if (scheduleType == ScheduleType.Interval)
        {
            if (!intervalMinutes.HasValue || intervalMinutes.Value < 1)
                return ToolJson.Error("'interval_minutes' must be >= 1 for interval schedule type.");
            scheduleConfig = scheduleConfig with { IntervalMinutes = intervalMinutes.Value };
        }
        else if (scheduleType == ScheduleType.Daily)
        {
            if (string.IsNullOrWhiteSpace(timeOfDay))
                return ToolJson.Error("'time_of_day' is required for daily schedule type (e.g. '09:00').");
            scheduleConfig = scheduleConfig with { TimeOfDay = timeOfDay };
        }
        else if (scheduleType == ScheduleType.Weekly)
        {
            if (string.IsNullOrWhiteSpace(timeOfDay))
                return ToolJson.Error("'time_of_day' is required for weekly schedule type.");
            if (string.IsNullOrWhiteSpace(dayOfWeekStr) || !Enum.TryParse<DayOfWeek>(dayOfWeekStr, true, out var dow))
                return ToolJson.Error("'day_of_week' is required for weekly schedule type (Monday-Sunday).");
            scheduleConfig = scheduleConfig with { TimeOfDay = timeOfDay, WeekDay = dow };
        }

        var now = DateTimeOffset.UtcNow;
        var taskId = Guid.NewGuid().ToString("N");
        var sessionId = $"sched_{taskId}";

        var task = new ScheduledTask
        {
            Id = taskId,
            Name = name,
            Prompt = prompt,
            Schedule = scheduleConfig,
            SessionId = sessionId,
            Enabled = true,
            CreatedBy = context.Session.Id,
            CreatedAt = now,
            NextRunAt = scheduleConfig.CalculateNextRun(now)
        };

        // 尝试创建飞书文档（仅当 FeishuCli 可用时）
        string? docUrl = null;
        if (_feishuCli is not null)
        {
            try
            {
                var initialContent = $"# 定时任务: {name}\n\n" +
                                     $"- **调度规则**: {scheduleConfig.ToDescription()}\n" +
                                     $"- **执行指令**: {prompt}\n" +
                                     $"- **创建时间**: {DateTimeOffset.Now:yyyy-MM-dd HH:mm}\n\n" +
                                     $"---\n\n";
                var createArgs = JsonSerializer.Serialize(new
                {
                    action = "create_doc",
                    title = $"定时任务: {name}",
                    content = initialContent
                });
                var createResult = await _feishuCli.ExecuteAsync(createArgs, ct);

                var docId = ExtractJsonString(createResult, "doc_id");
                if (docId is not null)
                {
                    task.FeishuDocId = docId;
                    var urlToken = ExtractJsonString(createResult, "url");
                    docUrl = urlToken ?? $"https://open.feishu.cn/docx/{docId}";
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ScheduleTaskTool] 创建飞书文档失败（任务仍会创建）: {ex.Message}");
            }
        }

        await _store.SaveAsync(task, ct);

        return ToolJson.Serialize(new
        {
            ok = true,
            task = new
            {
                task.Id,
                task.Name,
                schedule = new
                {
                    type = scheduleTypeStr,
                    time_of_day = timeOfDay,
                    interval_minutes = intervalMinutes,
                    day_of_week = dayOfWeekStr,
                    description = scheduleConfig.ToDescription()
                },
                task.Prompt,
                task.Enabled,
                task.SessionId,
                task.FeishuDocId,
                feishuDocUrl = docUrl,
                nextRunAt = task.NextRunAt?.ToString("yyyy-MM-dd HH:mm"),
                message = docUrl is not null
                    ? $"定时任务 '{name}' 已创建！调度: {scheduleConfig.ToDescription()}，下次执行: {task.NextRunAt:yyyy-MM-dd HH:mm}。执行结果将记录到飞书文档中。"
                    : $"定时任务 '{name}' 已创建！调度: {scheduleConfig.ToDescription()}，下次执行: {task.NextRunAt:yyyy-MM-dd HH:mm}。"
            }
        });
    }

    private async ValueTask<string> HandleListAsync(CancellationToken ct)
    {
        var tasks = await _store.ListAllAsync(ct);
        var items = tasks.Select(t => new
        {
            t.Id,
            t.Name,
            schedule = t.Schedule.ToDescription(),
            t.Enabled,
            t.RunCount,
            t.FeishuDocId,
            lastRunAt = t.LastRunAt?.ToString("yyyy-MM-dd HH:mm"),
            nextRunAt = t.NextRunAt?.ToString("yyyy-MM-dd HH:mm"),
            t.LastError
        }).ToArray();

        return ToolJson.Serialize(new { ok = true, count = items.Length, tasks = items });
    }

    private async ValueTask<string> HandleDeleteAsync(JsonElement root, CancellationToken ct)
    {
        var taskId = root.GetString("task_id") ?? "";
        if (string.IsNullOrWhiteSpace(taskId))
            return ToolJson.Error("'task_id' is required for delete action.");

        var task = await _store.LoadAsync(taskId, ct);
        if (task is null)
            return ToolJson.Error($"Task '{taskId}' not found.");

        await _store.DeleteAsync(taskId, ct);
        return ToolJson.Serialize(new { ok = true, message = $"定时任务 '{task.Name}' 已删除。" });
    }

    private async ValueTask<string> HandleToggleAsync(JsonElement root, CancellationToken ct)
    {
        var taskId = root.GetString("task_id") ?? "";
        if (string.IsNullOrWhiteSpace(taskId))
            return ToolJson.Error("'task_id' is required for toggle action.");

        var task = await _store.LoadAsync(taskId, ct);
        if (task is null)
            return ToolJson.Error($"Task '{taskId}' not found.");

        task.Enabled = !task.Enabled;

        // 重新启用时重新计算 NextRunAt
        if (task.Enabled)
            task.NextRunAt = task.Schedule.CalculateNextRun();

        await _store.SaveAsync(task, ct);

        return ToolJson.Serialize(new
        {
            ok = true,
            task.Name,
            task.Enabled,
            message = task.Enabled
                ? $"定时任务 '{task.Name}' 已启用，下次执行: {task.NextRunAt:yyyy-MM-dd HH:mm}"
                : $"定时任务 '{task.Name}' 已禁用。"
        });
    }

    private async ValueTask<string> HandleTriggerAsync(JsonElement root, ToolExecutionContext context, CancellationToken ct)
    {
        var taskId = root.GetString("task_id") ?? "";
        if (string.IsNullOrWhiteSpace(taskId))
            return ToolJson.Error("'task_id' is required for trigger action.");

        var task = await _store.LoadAsync(taskId, ct);
        if (task is null)
            return ToolJson.Error($"Task '{taskId}' not found.");

        // 通过 TaskRegistry 标记为手动触发
        var runId = $"sched_manual_{task.Id}_{DateTimeOffset.UtcNow:yyyyMMddHHmmss}";
        _taskRegistry.Register(new AgentTaskState
        {
            Id = runId,
            Type = TaskType.Scheduled,
            Status = TaskStatus.Pending,
            OwnerId = context.Session.Id,
            Label = $"[手动] {task.Name}",
            Description = task.Prompt
        });

        return ToolJson.Serialize(new
        {
            ok = true,
            runId,
            message = $"定时任务 '{task.Name}' 已加入手动触发队列，即将执行。可通过 task_output 工具查看 runId: {runId} 的执行结果。"
        });
    }

    private static string? ExtractJsonString(string json, string key)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty(key, out var el) && el.ValueKind == JsonValueKind.String)
                return el.GetString();
        }
        catch { }
        return null;
    }
}
