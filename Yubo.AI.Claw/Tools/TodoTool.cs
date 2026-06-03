using System.Collections.Concurrent;
using System.Text.Json;

namespace Yubo.AI.Claw;

/// <summary>
/// Todo 管理工具。支持 add / list / update / complete / remove 操作。
/// 内部用 ConcurrentDictionary 存储 TodoItem，同时注册到 TaskRegistry 提供统一视图。
/// </summary>
public sealed class TodoTool : IToolWithContext
{
    private readonly TaskRegistry _registry;
    private readonly ConcurrentDictionary<string, TodoItem> _todos = new(StringComparer.Ordinal);
    private int _idCounter;

    public TodoTool(TaskRegistry registry) => _registry = registry;

    public string Name => "todo";
    public ToolExposure Exposure => ToolExposure.OnDemand;
    public string Description =>
        "Manage a todo list. Actions: add (create a todo), list (view todos), " +
        "update (modify subject/description/status), complete (mark done), remove (delete).";

    public string ParameterSchema => """
        {
            "type": "object",
            "properties": {
                "action": {
                    "type": "string",
                    "enum": ["add", "list", "update", "complete", "remove"],
                    "description": "The action to perform"
                },
                "subject": { "type": "string", "description": "Todo subject (for add/update)" },
                "description": { "type": "string", "description": "Todo description (for add/update)" },
                "active_form": { "type": "string", "description": "Present continuous form (e.g. 'Writing tests')" },
                "id": { "type": "string", "description": "Todo item ID (for update/complete/remove)" },
                "status": { "type": "string", "enum": ["pending", "running", "completed"], "description": "Status to set (for update)" }
            },
            "required": ["action"]
        }
        """;

    public ValueTask<string> ExecuteAsync(string argumentsJson, CancellationToken ct)
        => new(ToolJson.Error("todo requires execution context."));

    public ValueTask<string> ExecuteAsync(string argumentsJson, ToolExecutionContext context, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
        var root = doc.RootElement;
        var action = root.GetString("action") ?? "list";

        var result = action switch
        {
            "add" => Add(root, context),
            "list" => List(context),
            "update" => Update(root, context),
            "complete" => Complete(root, context),
            "remove" => Remove(root, context),
            _ => ToolJson.Error($"Unknown action '{action}'. Supported: add, list, update, complete, remove")
        };

        return new ValueTask<string>(result);
    }

    private string Add(JsonElement root, ToolExecutionContext context)
    {
        var subject = root.GetString("subject");
        if (string.IsNullOrWhiteSpace(subject))
            return ToolJson.Error("'subject' is required for add action.");

        var id = $"todo_{Interlocked.Increment(ref _idCounter)}";

        var item = new TodoItem
        {
            Id = id,
            Subject = subject,
            Description = root.GetString("description"),
            ActiveForm = root.GetString("active_form"),
            OwnerId = context.Session.Id
        };

        _todos[id] = item;

        _registry.Register(new AgentTaskState
        {
            Id = id,
            Type = TaskType.Todo,
            Status = TaskStatus.Pending,
            OwnerId = context.Session.Id,
            Label = subject,
            Description = item.Description
        });

        return ToolJson.Serialize(item);
    }

    private string List(ToolExecutionContext context)
    {
        var items = _todos.Values
            .Where(t => t.OwnerId == context.Session.Id)
            .OrderBy(t => t.CreatedAtUtc)
            .ToArray();

        return ToolJson.Serialize(new { items });
    }

    private string Update(JsonElement root, ToolExecutionContext context)
    {
        var id = root.GetString("id");
        if (string.IsNullOrWhiteSpace(id) || !_todos.TryGetValue(id, out var item))
            return ToolJson.Error($"Todo '{id}' not found.");

        if (item.OwnerId != context.Session.Id)
            return ToolJson.Error($"Todo '{id}' not found.");

        var updated = item with
        {
            Subject = root.TryGetProperty("subject", out _) ? root.GetString("subject") ?? item.Subject : item.Subject,
            Description = root.TryGetProperty("description", out _) ? root.GetString("description") : item.Description,
            ActiveForm = root.TryGetProperty("active_form", out _) ? root.GetString("active_form") : item.ActiveForm,
            Status = root.TryGetProperty("status", out var statusEl)
                ? Enum.TryParse<TaskStatus>(statusEl.GetString(), ignoreCase: true, out var s) ? s : item.Status
                : item.Status,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };

        _todos[id] = updated;
        _registry.UpdateStatus(id, updated.Status);

        return ToolJson.Serialize(updated);
    }

    private string Complete(JsonElement root, ToolExecutionContext context)
    {
        var id = root.GetString("id");
        if (string.IsNullOrWhiteSpace(id) || !_todos.TryGetValue(id, out var item))
            return ToolJson.Error($"Todo '{id}' not found.");

        if (item.OwnerId != context.Session.Id)
            return ToolJson.Error($"Todo '{id}' not found.");

        var completed = item with { Status = TaskStatus.Completed, UpdatedAtUtc = DateTimeOffset.UtcNow };
        _todos[id] = completed;

        _registry.UpdateStatus(id, TaskStatus.Completed);
        _registry.SetOutput(id, "completed");

        return ToolJson.Serialize(completed);
    }

    private string Remove(JsonElement root, ToolExecutionContext context)
    {
        var id = root.GetString("id");
        if (string.IsNullOrWhiteSpace(id) || !_todos.TryGetValue(id, out var item))
            return ToolJson.Error($"Todo '{id}' not found.");

        if (item.OwnerId != context.Session.Id)
            return ToolJson.Error($"Todo '{id}' not found.");

        _todos.TryRemove(id, out _);
        _registry.Remove(id);

        return ToolJson.Serialize(new { id, status = "removed" });
    }
}
