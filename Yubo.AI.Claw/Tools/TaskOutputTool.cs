using System.Text.Json;

namespace Yubo.AI.Claw;

/// <summary>
/// 查询指定任务的输出结果。按 OwnerId 隔离。
/// </summary>
public sealed class TaskOutputTool : IToolWithContext
{
    private readonly TaskRegistry _registry;

    public TaskOutputTool(TaskRegistry registry) => _registry = registry;

    public string Name => "task_output";
    public ToolExposure Exposure => ToolExposure.OnDemand;
    public string Description =>
        "Get the output of a completed or running task by its ID. Only works for tasks owned by your session.";
    public string ParameterSchema => """
        {
            "type": "object",
            "properties": {
                "task_id": { "type": "string", "description": "The task ID to query output for" }
            },
            "required": ["task_id"]
        }
        """;

    public ValueTask<string> ExecuteAsync(string argumentsJson, CancellationToken ct)
        => new(ToolJson.Error("task_output requires execution context."));

    public ValueTask<string> ExecuteAsync(string argumentsJson, ToolExecutionContext context, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
        var taskId = doc.RootElement.GetString("task_id");

        if (string.IsNullOrWhiteSpace(taskId))
            return new ValueTask<string>(ToolJson.Error("task_id is required."));

        var task = _registry.Find(taskId);
        if (task is null || task.OwnerId != context.Session.Id)
            return new ValueTask<string>(ToolJson.Error($"Task '{taskId}' not found."));

        return new ValueTask<string>(ToolJson.Serialize(new
        {
            task.Id,
            task.Status,
            task.Output,
            task.UpdatedAtUtc
        }));
    }
}
