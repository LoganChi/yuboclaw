using System.Text.Json;

namespace Yubo.AI.Claw;

/// <summary>
/// 列出当前会话的任务。支持按 Type/Status 过滤。
/// </summary>
public sealed class TaskListTool : IToolWithContext
{
    private readonly TaskRegistry _registry;

    public TaskListTool(TaskRegistry registry) => _registry = registry;

    public string Name => "task_list";
    public ToolExposure Exposure => ToolExposure.OnDemand;
    public string Description =>
        "List tasks for the current session. Optionally filter by type (todo/delegation/process) or status.";
    public string ParameterSchema => """
        {
            "type": "object",
            "properties": {
                "type": { "type": "string", "enum": ["todo", "delegation", "process"], "description": "Filter by task type" },
                "status": { "type": "string", "enum": ["pending", "running", "completed", "failed", "killed"], "description": "Filter by status" }
            }
        }
        """;

    public ValueTask<string> ExecuteAsync(string argumentsJson, CancellationToken ct)
        => new(ToolJson.Error("task_list requires execution context."));

    public ValueTask<string> ExecuteAsync(string argumentsJson, ToolExecutionContext context, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
        var root = doc.RootElement;

        var tasks = _registry.ListByOwner(context.Session.Id);

        if (root.TryGetProperty("type", out var typeEl)
            && Enum.TryParse<TaskType>(typeEl.GetString(), ignoreCase: true, out var filterType))
        {
            tasks = tasks.Where(t => t.Type == filterType).ToArray();
        }

        if (root.TryGetProperty("status", out var statusEl)
            && Enum.TryParse<TaskStatus>(statusEl.GetString(), ignoreCase: true, out var filterStatus))
        {
            tasks = tasks.Where(t => t.Status == filterStatus).ToArray();
        }

        var result = tasks.Select(t => new
        {
            t.Id,
            t.Type,
            t.Status,
            t.Label,
            t.Description,
            t.Output,
            t.CreatedAtUtc,
            t.UpdatedAtUtc
        });

        return new ValueTask<string>(ToolJson.Serialize(new { tasks = result }));
    }
}
