using System.Text.Json;

namespace Yubo.AI.Claw;

/// <summary>
/// 项目级持久记忆工具。跨会话保存和回忆项目上下文
/// （架构决策、约定、技术债等），以项目 ID 为粒度隔离。
/// 内部以 project:{projectId}:{key} 格式存储到 IMemoryStore。
/// </summary>
public sealed class ProjectMemoryTool : IToolWithContext
{
    private readonly IMemoryStore _store;
    private readonly string _projectId;

    public ProjectMemoryTool(IMemoryStore store, string projectId)
    {
        _store = store;
        _projectId = projectId;
    }

    public string Name => "project_memory";
    public string Description =>
        "Project-scoped persistent memory for saving and recalling project context " +
        "(architecture decisions, conventions, tech debt, etc.). " +
        "Actions: save, get, list, search, delete.";
    public string ParameterSchema => """
        {
            "type": "object",
            "properties": {
                "action": {
                    "type": "string",
                    "enum": ["save", "get", "list", "search", "delete"],
                    "description": "The action to perform"
                },
                "key": { "type": "string", "description": "Note key (for save/get/delete)" },
                "content": { "type": "string", "description": "Note content (for save)" },
                "query": { "type": "string", "description": "Search query (for search)" }
            },
            "required": ["action"]
        }
        """;

    public ValueTask<string> ExecuteAsync(string argumentsJson, CancellationToken ct)
        => new(ToolJson.Error("project_memory requires execution context."));

    public async ValueTask<string> ExecuteAsync(string argumentsJson, ToolExecutionContext context, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
        var root = doc.RootElement;
        var action = root.GetString("action") ?? "list";

        return action switch
        {
            "save" => await SaveAsync(root, ct),
            "get" => await GetAsync(root, ct),
            "list" => await ListAsync(ct),
            "search" => await SearchAsync(root, ct),
            "delete" => await DeleteAsync(root, ct),
            _ => ToolJson.Error($"Unknown action '{action}'. Supported: save, get, list, search, delete")
        };
    }

    private string FullKey(string key) => $"project:{_projectId}:{key}";
    private string Prefix() => $"project:{_projectId}:";

    private async ValueTask<string> SaveAsync(JsonElement root, CancellationToken ct)
    {
        var key = root.GetString("key");
        if (string.IsNullOrWhiteSpace(key))
            return ToolJson.Error("'key' is required for save action.");

        var content = root.GetString("content");
        if (string.IsNullOrWhiteSpace(content))
            return ToolJson.Error("'content' is required for save action.");

        var fullKey = FullKey(key);
        await _store.SaveNoteAsync(fullKey, content, ct);

        return ToolJson.Serialize(new { key, status = "saved" });
    }

    private async ValueTask<string> GetAsync(JsonElement root, CancellationToken ct)
    {
        var key = root.GetString("key");
        if (string.IsNullOrWhiteSpace(key))
            return ToolJson.Error("'key' is required for get action.");

        var fullKey = FullKey(key);
        var content = await _store.LoadNoteAsync(fullKey, ct);

        if (content is null)
            return ToolJson.Error($"Note '{key}' not found.");

        return ToolJson.Serialize(new { key, content });
    }

    private async ValueTask<string> ListAsync(CancellationToken ct)
    {
        var prefix = Prefix();
        var keys = await _store.ListNotesWithPrefixAsync(prefix, ct);

        var relativeKeys = keys
            .Select(k => k[prefix.Length..])
            .ToArray();

        return ToolJson.Serialize(new { keys = relativeKeys });
    }

    private async ValueTask<string> SearchAsync(JsonElement root, CancellationToken ct)
    {
        var query = root.GetString("query");
        if (string.IsNullOrWhiteSpace(query))
            return ToolJson.Error("'query' is required for search action.");

        var prefix = Prefix();
        var results = await _store.SearchNotesAsync(query, prefix, limit: 10, ct);

        var mapped = results.Select(r => new
        {
            key = r.Key[prefix.Length..],
            r.Content,
            r.Score
        }).ToArray();

        return ToolJson.Serialize(new { results = mapped });
    }

    private async ValueTask<string> DeleteAsync(JsonElement root, CancellationToken ct)
    {
        var key = root.GetString("key");
        if (string.IsNullOrWhiteSpace(key))
            return ToolJson.Error("'key' is required for delete action.");

        var fullKey = FullKey(key);
        var existing = await _store.LoadNoteAsync(fullKey, ct);
        if (existing is null)
            return ToolJson.Error($"Note '{key}' not found.");

        await _store.DeleteNoteAsync(fullKey, ct);
        return ToolJson.Serialize(new { key, status = "deleted" });
    }
}
