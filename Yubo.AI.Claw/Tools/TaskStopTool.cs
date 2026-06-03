using System.Text.Json;

namespace Yubo.AI.Claw;

/// <summary>
/// 停止（Kill）指定任务。按 OwnerId 隔离。
/// </summary>
public sealed class TaskStopTool : IToolWithContext
{
    private readonly TaskRegistry _registry;

    public TaskStopTool(TaskRegistry registry) => _registry = registry;

    public string Name => "task_stop";
    public ToolExposure Exposure => ToolExposure.OnDemand;
    public string Description =>
        "Stop (kill) a running task by its ID. Only works for tasks owned by your session.";
    public string ParameterSchema => """
        {
            "type": "object",
            "properties": {
                "task_id": { "type": "string", "description": "The task ID to stop" }
            },
            "required": ["task_id"]
        }
        """;

    public ValueTask<string> ExecuteAsync(string argumentsJson, CancellationToken ct)
        => new(ToolJson.Error("task_stop requires execution context."));

    public async ValueTask<string> ExecuteAsync(string argumentsJson, ToolExecutionContext context, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
        var taskId = doc.RootElement.GetString("task_id");

        if (string.IsNullOrWhiteSpace(taskId))
            return ToolJson.Error("task_id is required.");

        var task = _registry.Find(taskId);
        if (task is null || task.OwnerId != context.Session.Id)
            return ToolJson.Error($"Task '{taskId}' not found.");

        var killed = await _registry.KillAsync(taskId, ct);
        if (!killed)
            return ToolJson.Error($"Failed to kill task '{taskId}'.");

        return ToolJson.Serialize(new { taskId, status = TaskStatus.Killed });
    }
}
