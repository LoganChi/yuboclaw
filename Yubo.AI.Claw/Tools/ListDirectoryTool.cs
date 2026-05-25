using System.Text;
using System.Text.Json;

namespace Yubo.AI.Claw;

/// <summary>
/// 列出目录内容。返回文件名、大小、最后修改时间。
/// </summary>
public sealed class ListDirectoryTool : ITool
{
    private readonly ToolingConfig _config;

    public ListDirectoryTool(ToolingConfig config) => _config = config;

    public string Name => "list_directory";
    public string Description => "List files and subdirectories in a directory. Returns name, size, and last modified time.";
    public string ParameterSchema =>
        """{"type":"object","properties":{"path":{"type":"string","description":"Directory path to list"},"recursive":{"type":"boolean","description":"List recursively (default false)"}},"required":["path"]}""";

    public ValueTask<string> ExecuteAsync(string argumentsJson, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(argumentsJson);
        var path = doc.RootElement.GetProperty("path").GetString()!;
        var recursive = doc.RootElement.TryGetProperty("recursive", out var r) && r.GetBoolean();

        if (!ToolPathPolicy.IsReadAllowed(_config, path))
            return new ValueTask<string>("Error: Read access denied for path: " + path);

        if (!Directory.Exists(path))
            return new ValueTask<string>("Error: Directory not found: " + path);

        var sb = new StringBuilder(4096);
        sb.AppendLine($"[directory: {path}]");

        var enumerationOptions = new EnumerationOptions
        {
            RecurseSubdirectories = recursive,
            IgnoreInaccessible = true
        };

        try
        {
            var entries = recursive
                ? Directory.EnumerateFileSystemEntries(path, "*", enumerationOptions)
                : Directory.EnumerateFileSystemEntries(path);

            var count = 0;
            const int maxEntries = 500;

            foreach (var entry in entries)
            {
                if (count >= maxEntries)
                {
                    sb.AppendLine($"\n[truncated: more entries, total exceeds {maxEntries}]");
                    break;
                }

                var isDir = Directory.Exists(entry);
                var name = Path.GetFileName(entry) ?? Path.GetDirectoryName(entry) ?? entry;
                var relativePath = recursive ? Path.GetRelativePath(path, entry) : name;

                if (isDir)
                {
                    sb.AppendLine($"  {relativePath}/");
                }
                else
                {
                    var fi = new FileInfo(entry);
                    var size = FormatSize(fi.Length);
                    var modified = fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm");
                    sb.AppendLine($"  {relativePath}  ({size}, {modified})");
                }

                count++;
            }

            if (count == 0)
                sb.AppendLine("  (empty directory)");
        }
        catch (UnauthorizedAccessException ex)
        {
            sb.AppendLine($"Error: {ex.Message}");
        }

        return new ValueTask<string>(sb.ToString());
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes}B",
        < 1024 * 1024 => $"{bytes / 1024}KB",
        < 1024 * 1024 * 1024 => $"{bytes / (1024 * 1024)}MB",
        _ => $"{bytes / (1024 * 1024 * 1024)}GB"
    };
}
