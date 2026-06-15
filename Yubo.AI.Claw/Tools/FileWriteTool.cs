using System.Text.Json;

namespace Yubo.AI.Claw;

/// <summary>
/// 写入本地文件。通过 ToolPathPolicy 校验写入权限，声明 IsMutation。
/// </summary>
public sealed class FileWriteTool : ITool, IToolActionDescriptorProvider
{
    private readonly ToolingConfig _config;

    public FileWriteTool(ToolingConfig config) => _config = config;

    public string Name => "write_file";
    public string Description =>
        $"Write content to a file. Only these directories are allowed: {string.Join(", ", _config.AllowedWriteRoots)}. Create subdirectories as needed under these roots.";
    public string ParameterSchema =>
        """{"type":"object","properties":{"path":{"type":"string","description":"File path to write (must be under an allowed directory)"},"content":{"type":"string","description":"Content to write"}},"required":["path","content"]}""";

    public ToolActionDescriptor ResolveActionDescriptor(string argumentsJson) =>
        new() { IsMutation = true, RequiresApproval = true, Summary = "Write to file" };

    public async ValueTask<string> ExecuteAsync(string argumentsJson, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(argumentsJson);
        var path = doc.RootElement.GetProperty("path").GetString()!;
        var content = doc.RootElement.GetProperty("content").GetString()!;

        if (!ToolPathPolicy.IsWriteAllowed(_config, path))
        {
            var allowed = string.Join(", ", _config.AllowedWriteRoots);
            return $"Error: Write access denied for path: {path}. Allowed write directories: {allowed}";
        }

        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            Directory.CreateDirectory(dir);

        await File.WriteAllTextAsync(path, content, ct);
        return $"Wrote {content.Length} chars to {path}";
    }
}
