using System.Text;
using System.Text.Json;

namespace Yubo.AI.Claw;

/// <summary>
/// 读取本地文件内容。支持行数限制和路径白名单安全校验。
/// </summary>
public sealed class FileReadTool : ITool
{
    private readonly ToolingConfig _config;

    public FileReadTool(ToolingConfig config) => _config = config;

    public string Name => "read_file";
    public string Description => "Read the contents of a file from the local filesystem.";
    public string ParameterSchema =>
        """{"type":"object","properties":{"path":{"type":"string","description":"File path to read"},"max_lines":{"type":"integer","description":"Maximum lines to return (default 200)"}},"required":["path"]}""";

    public async ValueTask<string> ExecuteAsync(string argumentsJson, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(argumentsJson);
        var path = doc.RootElement.GetProperty("path").GetString()!;
        var maxLines = doc.RootElement.TryGetProperty("max_lines", out var ml) ? ml.GetInt32() : 200;
        maxLines = Math.Clamp(maxLines, 1, 5000);

        if (!ToolPathPolicy.IsReadAllowed(_config, path))
            return $"Error: Read access denied for path: {path}";

        if (!File.Exists(path))
            return $"Error: File not found: {path}";

        await using var stream = new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.Open,
            Access = FileAccess.Read,
            Share = FileShare.Read,
            Options = FileOptions.Asynchronous | FileOptions.SequentialScan
        });

        using var reader = new StreamReader(stream);
        var sb = new StringBuilder(4096);
        var read = 0;
        while (read < maxLines)
        {
            var line = await reader.ReadLineAsync(ct);
            if (line is null) break;
            if (read > 0) sb.Append('\n');
            sb.Append(line);
            read++;
        }

        if (read >= maxLines)
        {
            var extra = await reader.ReadLineAsync(ct);
            if (extra is not null)
                sb.Append("\n[truncated: more lines]");
        }

        return sb.ToString();
    }
}
