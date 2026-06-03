using System.Text.Json;

namespace Yubo.AI.Claw;

/// <summary>
/// 记忆检索工具。通过键检索特定的记忆笔记。
/// 与 MemoryNoteTool、MemorySearchTool 配套使用。
/// 键以 {senderId}:{key} 格式存储，实现会话级隔离。
/// </summary>
public sealed class MemoryGetTool : IToolWithContext
{
    private readonly IMemoryStore _store;

    public MemoryGetTool(IMemoryStore store) => _store = store;

    public string Name => "memory_get";
    public ToolExposure Exposure => ToolExposure.OnDemand;
    public string Description =>
        "Retrieve memory notes by key. Actions: get (retrieve a note by key), list (list all note keys for current session).";
    public string ParameterSchema => """
        {
            "type": "object",
            "properties": {
                "action": {
                    "type": "string",
                    "enum": ["get", "list"],
                    "description": "The action to perform"
                },
                "key": { "type": "string", "description": "Note key to retrieve (for get action)" }
            },
            "required": ["action"]
        }
        """;

    public ValueTask<string> ExecuteAsync(string argumentsJson, CancellationToken ct)
        => new(ToolJson.Error("memory_get requires execution context."));

    public async ValueTask<string> ExecuteAsync(string argumentsJson, ToolExecutionContext context, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
        var root = doc.RootElement;
        var action = root.GetString("action") ?? "list";

        return action switch
        {
            "get" => await GetAsync(root, context, ct),
            "list" => await ListAsync(context, ct),
            _ => ToolJson.Error($"Unknown action '{action}'. Supported: get, list")
        };
    }

    private async ValueTask<string> GetAsync(JsonElement root, ToolExecutionContext context, CancellationToken ct)
    {
        var key = root.GetString("key");
        if (string.IsNullOrWhiteSpace(key))
            return ToolJson.Error("'key' is required for get action.");

        var fullKey = $"{context.Session.SenderId}:{key}";
        var content = await _store.LoadNoteAsync(fullKey, ct);

        if (content is null)
            return ToolJson.Error($"Note '{key}' not found.");

        return ToolJson.Serialize(new { key, content });
    }

    private async ValueTask<string> ListAsync(ToolExecutionContext context, CancellationToken ct)
    {
        var prefix = $"{context.Session.SenderId}:";
        var keys = await _store.ListNotesWithPrefixAsync(prefix, ct);

        // 去掉前缀，只返回相对 key
        var relativeKeys = keys
            .Select(k => k[prefix.Length..])
            .ToArray();

        return ToolJson.Serialize(new { keys = relativeKeys });
    }
}
