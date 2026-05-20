using System.Text.Json;

namespace Yubo.AI.Claw;

/// <summary>
/// 持久化记忆笔记工具。支持 read/write 两个 action。
/// 跨会话保持 Agent 的"灵魂"——用户偏好、项目上下文等。
/// </summary>
public sealed class MemoryNoteTool : ITool, IToolActionDescriptorProvider
{
    private readonly IMemoryStore _store;

    public MemoryNoteTool(IMemoryStore store) => _store = store;

    public string Name => "memory";
    public string Description =>
        "Read or write persistent memory notes. Use to remember user preferences, project context, and important information across sessions.";
    public string ParameterSchema =>
        """{"type":"object","properties":{"action":{"type":"string","enum":["read","write"]},"key":{"type":"string","description":"Note identifier"},"content":{"type":"string","description":"Content to write (only for write action)"}},"required":["action","key"]}""";

    public ToolActionDescriptor ResolveActionDescriptor(string argumentsJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(argumentsJson);
            var action = doc.RootElement.TryGetProperty("action", out var a) ? a.GetString() : "";
            var isWrite = string.Equals(action, "write", StringComparison.OrdinalIgnoreCase);
            return new ToolActionDescriptor
            {
                IsMutation = isWrite,
                RequiresApproval = false,
                Summary = isWrite ? "Write a memory note" : "Read a memory note"
            };
        }
        catch
        {
            return new ToolActionDescriptor { IsMutation = false, RequiresApproval = false };
        }
    }

    public async ValueTask<string> ExecuteAsync(string argumentsJson, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(argumentsJson);
        var action = doc.RootElement.GetProperty("action").GetString()!;
        var key = doc.RootElement.GetProperty("key").GetString()!;

        if (string.IsNullOrWhiteSpace(key))
            return "Error: key is required.";

        return action.ToLowerInvariant() switch
        {
            "read" => await _store.LoadNoteAsync(key, ct) ?? $"No note found for key: {key}",
            "write" => await WriteNote(doc.RootElement, key, ct),
            _ => $"Unknown action: {action}. Use 'read' or 'write'."
        };
    }

    private async Task<string> WriteNote(JsonElement root, string key, CancellationToken ct)
    {
        if (!root.TryGetProperty("content", out var contentEl) || contentEl.ValueKind != JsonValueKind.String)
            return "Error: 'content' is required for write action.";

        var content = contentEl.GetString()!;
        await _store.SaveNoteAsync(key, content, ct);
        return $"Saved note: {key}";
    }
}
