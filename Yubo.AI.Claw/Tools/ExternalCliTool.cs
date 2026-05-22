using System.Text.Json;

namespace Yubo.AI.Claw;

/// <summary>
/// 治理化外部 CLI 工具。仅允许执行白名单中的命令（如 git、gh、kubectl）。
/// 命令通过前缀匹配判断是否在允许列表中，防止执行任意 shell 命令。
/// </summary>
public sealed class ExternalCliTool : IToolWithContext, IToolActionDescriptorProvider
{
    private readonly HashSet<string> _allowedPrefixes;
    private readonly ProcessManager _manager;
    private readonly ToolingConfig _config;

    public ExternalCliTool(string[] allowedCommands, ProcessManager manager, ToolingConfig config)
    {
        _allowedPrefixes = new HashSet<string>(allowedCommands, StringComparer.OrdinalIgnoreCase);
        _manager = manager;
        _config = config;
    }

    public string Name => "external_cli";
    public string Description =>
        "Run governed external CLI commands from an allowlist (e.g. git, gh, kubectl). " +
        "Not a free shell — only whitelisted commands are permitted.";
    public string ParameterSchema => """
        {
            "type": "object",
            "properties": {
                "action": {
                    "type": "string",
                    "enum": ["run"],
                    "description": "The action to perform"
                },
                "command": { "type": "string", "description": "The CLI command to execute (must start with an allowed prefix)" }
            },
            "required": ["action", "command"]
        }
        """;

    public ValueTask<string> ExecuteAsync(string argumentsJson, CancellationToken ct)
        => new(ToolJson.Error("external_cli requires execution context."));

    public ValueTask<string> ExecuteAsync(string argumentsJson, ToolExecutionContext context, CancellationToken ct)
    {
        if (!_config.AllowShell)
            return new(ToolJson.Error("Shell execution is disabled by configuration."));

        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
        var root = doc.RootElement;
        var action = root.GetString("action") ?? "";

        var result = action switch
        {
            "run" => Run(root, context),
            _ => ToolJson.Error($"Unknown action '{action}'. Supported: run")
        };

        return new(result);
    }

    public ToolActionDescriptor ResolveActionDescriptor(string argumentsJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(argumentsJson);
            var action = doc.RootElement.TryGetProperty("action", out var a) ? a.GetString() ?? "" : "";

            return action switch
            {
                "run" => new() { IsMutation = true, RequiresApproval = true, Summary = "Execute external CLI command" },
                _ => new() { IsMutation = false, Summary = $"External CLI ({action})" }
            };
        }
        catch
        {
            return new() { IsMutation = false, Summary = "External CLI (unknown action)" };
        }
    }

    private string Run(JsonElement root, ToolExecutionContext context)
    {
        var command = root.GetString("command");
        if (string.IsNullOrWhiteSpace(command))
            return ToolJson.Error("'command' is required for run action.");

        // 提取命令前缀（第一个 token）
        var prefix = ExtractPrefix(command);
        if (!_allowedPrefixes.Contains(prefix))
            return ToolJson.Error(
                $"Command '{prefix}' is not allowed. Allowed commands: {string.Join(", ", _allowedPrefixes)}");

        var handle = _manager.Start(command, context.Session.Id);
        return ToolJson.Serialize(new
        {
            processId = handle.ProcessId,
            command = handle.CommandPreview,
            status = "started"
        });
    }

    /// <summary>
    /// 提取命令行的第一个 token 作为前缀。
    /// "git status" → "git", "echo hello" → "echo"
    /// </summary>
    private static string ExtractPrefix(string command)
    {
        var span = command.AsSpan().TrimStart();
        var spaceIdx = span.IndexOf(' ');
        return spaceIdx >= 0
            ? span[..spaceIdx].ToString()
            : span.ToString();
    }
}
