using System.Text.Json;

namespace Yubo.AI.Claw;

/// <summary>
/// 精准文本替换编辑文件。比 FileWriteTool 的全量覆写更安全，
/// 适合 AI Agent 做小范围修改。
/// </summary>
public sealed class EditFileTool : ITool, IToolActionDescriptorProvider
{
    private readonly ToolingConfig _config;

    public EditFileTool(ToolingConfig config) => _config = config;

    public string Name => "edit_file";
    public string Description => "Edit a file by replacing a specific text string with new text. Safer than write_file for targeted changes.";
    public string ParameterSchema =>
        """{"type":"object","properties":{"path":{"type":"string","description":"File path to edit"},"old_text":{"type":"string","description":"Exact text to find and replace"},"new_text":{"type":"string","description":"Replacement text"},"replace_all":{"type":"boolean","description":"Replace all occurrences (default: false)"}},"required":["path","old_text","new_text"]}""";

    public ToolActionDescriptor ResolveActionDescriptor(string argumentsJson) =>
        new() { IsMutation = true, RequiresApproval = true, Summary = "Edit file" };

    public async ValueTask<string> ExecuteAsync(string argumentsJson, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(argumentsJson);
        var root = doc.RootElement;

        var path = GetString(root, "path");
        if (string.IsNullOrWhiteSpace(path))
            return "Error: 'path' is required.";

        if (!ToolPathPolicy.IsWriteAllowed(_config, path))
        {
            var allowed = string.Join(", ", _config.AllowedWriteRoots);
            return $"Error: Write access denied for path: {path}. Allowed write directories: {allowed}";
        }

        if (!File.Exists(path))
            return $"Error: File not found: {path}";

        var oldText = GetString(root, "old_text");
        if (string.IsNullOrEmpty(oldText))
            return "Error: 'old_text' is required and must not be empty.";

        var newText = GetString(root, "new_text") ?? "";
        var replaceAll = root.TryGetProperty("replace_all", out var ra) &&
                         ra.ValueKind == JsonValueKind.True;

        var content = await File.ReadAllTextAsync(path, ct);

        if (!content.Contains(oldText, StringComparison.Ordinal))
            return "Error: 'old_text' not found in file.";

        if (!replaceAll)
        {
            var firstIdx = content.IndexOf(oldText, StringComparison.Ordinal);
            var lastIdx = content.LastIndexOf(oldText, StringComparison.Ordinal);
            if (firstIdx != lastIdx)
                return "Error: 'old_text' appears multiple times. Set replace_all=true or provide more context to make it unique.";
        }

        var updated = replaceAll
            ? content.Replace(oldText, newText, StringComparison.Ordinal)
            : ReplaceFirst(content, oldText, newText);

        // 原子写入：先写 .tmp 再覆盖
        var tmp = path + ".tmp";
        try
        {
            await File.WriteAllTextAsync(tmp, updated, ct);
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            try { File.Delete(tmp); } catch { /* best-effort */ }
            throw;
        }

        var count = replaceAll ? CountOccurrences(content, oldText) : 1;
        return $"Replaced {count} occurrence(s) in {path}.";
    }

    private static string ReplaceFirst(string source, string oldValue, string newValue)
    {
        var idx = source.IndexOf(oldValue, StringComparison.Ordinal);
        if (idx < 0) return source;
        return string.Concat(source.AsSpan(0, idx), newValue, source.AsSpan(idx + oldValue.Length));
    }

    private static int CountOccurrences(string source, string value)
    {
        var count = 0;
        var idx = 0;
        while ((idx = source.IndexOf(value, idx, StringComparison.Ordinal)) >= 0)
        {
            count++;
            idx += value.Length;
        }
        return count;
    }

    private static string? GetString(JsonElement root, string property)
        => root.TryGetProperty(property, out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString()
            : null;
}
