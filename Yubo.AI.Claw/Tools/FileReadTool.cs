using System.Text;
using System.Text.Json;

namespace Yubo.AI.Claw;

/// <summary>
/// 读取本地文件内容。支持偏移、行数限制和路径白名单安全校验。
/// </summary>
public sealed class FileReadTool : ITool
{
    private readonly ToolingConfig _config;

    public FileReadTool(ToolingConfig config) => _config = config;

    public string Name => "read_file";
    public string Description => "Read the contents of a file from the local filesystem. Supports offset for reading from a specific line.";
    public string ParameterSchema =>
        """{"type":"object","properties":{"path":{"type":"string","description":"File path to read"},"offset":{"type":"integer","description":"Line number to start reading from (1-based, default 1)"},"max_lines":{"type":"integer","description":"Maximum lines to return (default 200)"}},"required":["path"]}""";

    public async ValueTask<string> ExecuteAsync(string argumentsJson, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(argumentsJson);
        var path = doc.RootElement.GetProperty("path").GetString()!;
        var offset = doc.RootElement.TryGetProperty("offset", out var off) ? off.GetInt32() : 1;
        offset = Math.Max(offset, 1);
        var maxLines = doc.RootElement.TryGetProperty("max_lines", out var ml) ? ml.GetInt32() : 200;
        maxLines = Math.Clamp(maxLines, 1, 5000);

        if (!ToolPathPolicy.IsReadAllowed(_config, path))
            return $"Error: Read access denied for path: {path}";

        if (!File.Exists(path))
            return $"Error: File not found: {path}";

        var lines = await File.ReadAllLinesAsync(path, ct);
        var totalLines = lines.Length;

        if (offset > totalLines)
            return $"Error: offset {offset} exceeds total lines ({totalLines})";

        var end = Math.Min(offset - 1 + maxLines, totalLines);
        var slice = lines[(offset - 1)..end];

        var sb = new StringBuilder(4096);
        sb.Append($"[file: {path}, lines {offset}-{end} of {totalLines}]\n");
        sb.Append(string.Join('\n', slice));

        if (end < totalLines)
        {
            var remaining = totalLines - end;
            sb.Append($"\n[truncated: {remaining} more lines, use offset={end + 1} to continue]");
        }

        return sb.ToString();
    }
}
