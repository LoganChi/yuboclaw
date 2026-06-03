using System.Text;
using System.Text.Json;

namespace Yubo.AI.Claw;

/// <summary>
/// 后台进程管理工具。支持 start / poll / log / wait / kill / list 操作。
/// 长时间运行的进程（如 dev server）可以通过此工具异步管理。
/// </summary>
public sealed class ProcessTool : IToolWithContext
{
    private readonly ProcessManager _manager;
    private readonly ToolingConfig _config;
    private readonly TaskRegistry? _registry;

    public ProcessTool(ProcessManager manager, ToolingConfig config, TaskRegistry? registry = null)
    {
        _manager = manager;
        _config = config;
        _registry = registry;
    }

    public string Name => "process";
    public ToolExposure Exposure => ToolExposure.OnDemand;
    public string Description => "Manage long-running background processes. Supports start, list, poll, log, wait, and kill actions.";
    public string ParameterSchema => """
        {
          "type": "object",
          "properties": {
            "action": { "type": "string", "enum": ["start", "list", "poll", "log", "wait", "kill"], "default": "start" },
            "command": { "type": "string", "description": "Shell command to start when action=start" },
            "process_id": { "type": "string", "description": "Process id for poll/log/wait/kill" },
            "timeout_seconds": { "type": "integer", "minimum": 1, "maximum": 3600 },
            "max_chars": { "type": "integer", "minimum": 1, "maximum": 65536 },
            "working_directory": { "type": "string" }
          },
          "required": ["action"]
        }
        """;

    public ValueTask<string> ExecuteAsync(string argumentsJson, CancellationToken ct)
        => new("Error: process requires execution context.");

    public async ValueTask<string> ExecuteAsync(string argumentsJson, ToolExecutionContext context, CancellationToken ct)
    {
        if (!_config.AllowShell)
            return "Error: process is disabled because shell execution is disabled by configuration.";

        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
        var root = doc.RootElement;
        var action = root.GetString("action") ?? "start";

        return action switch
        {
            "start" => Start(root, context, ct),
            "list" => List(context),
            "poll" => Poll(root, context),
            "log" => Log(root, context),
            "wait" => await WaitAsync(root, context, ct),
            "kill" => await KillAsync(root, context, ct),
            _ => "Error: Unknown action. Valid actions are start, list, poll, log, wait, and kill."
        };
    }

    private string Start(JsonElement root, ToolExecutionContext context, CancellationToken ct)
    {
        var command = root.GetString("command");
        if (string.IsNullOrWhiteSpace(command))
            return "Error: command is required for process start.";

        var timeout = root.GetInt("timeout_seconds") ?? 180;
        var cwd = root.GetString("working_directory");

        var handle = _manager.Start(command, context.Session.Id, cwd, timeout);

        // 注册到 TaskRegistry，killCallback 委派到 ProcessManager
        _registry?.Register(new AgentTaskState
        {
            Id = handle.ProcessId,
            Type = TaskType.Process,
            Status = TaskStatus.Running,
            OwnerId = context.Session.Id,
            Label = command,
            Description = $"Working directory: {cwd ?? "default"}"
        }, killCallback: async (taskId, killCt) =>
        {
            return await _manager.KillAsync(taskId, context.Session.Id, killCt);
        });

        return $"Started process {handle.ProcessId}\ncommand: {handle.CommandPreview}";
    }

    private string List(ToolExecutionContext context)
    {
        var items = _manager.List(context.Session.Id);
        if (items.Count == 0)
            return $"No background processes found for session {context.Session.Id}.";

        var sb = new StringBuilder();
        foreach (var item in items)
            sb.AppendLine($"{item.ProcessId} [{item.State}] {item.CommandPreview}");
        return sb.ToString().TrimEnd();
    }

    private string Poll(JsonElement root, ToolExecutionContext context)
    {
        var processId = root.GetString("process_id");
        if (string.IsNullOrWhiteSpace(processId))
            return "Error: process_id is required.";

        var status = _manager.GetStatus(processId, context.Session.Id);
        if (status is null)
            return $"Error: process '{processId}' was not found.";

        return $"{status.ProcessId} [{status.State}] exit={status.ExitCode?.ToString() ?? "-"} stdout={status.StdoutBytes} stderr={status.StderrBytes}";
    }

    private string Log(JsonElement root, ToolExecutionContext context)
    {
        var processId = root.GetString("process_id");
        if (string.IsNullOrWhiteSpace(processId))
            return "Error: process_id is required.";

        var maxChars = root.GetInt("max_chars") ?? 8192;
        var log = _manager.ReadLog(processId, context.Session.Id, maxChars: maxChars);

        if (log is null)
            return $"Error: process '{processId}' was not found.";

        return $"[stdout]\n{log.Stdout}\n[stderr]\n{log.Stderr}\n[next_stdout_offset={log.NextStdoutOffset} next_stderr_offset={log.NextStderrOffset}]";
    }

    private async Task<string> WaitAsync(JsonElement root, ToolExecutionContext context, CancellationToken ct)
    {
        var processId = root.GetString("process_id");
        if (string.IsNullOrWhiteSpace(processId))
            return "Error: process_id is required.";

        var status = await _manager.WaitForExitAsync(processId, context.Session.Id, ct);
        if (status is null)
            return $"Error: process '{processId}' was not found.";

        return $"{status.ProcessId} completed with state={status.State} exit={status.ExitCode?.ToString() ?? "-"}";
    }

    private async Task<string> KillAsync(JsonElement root, ToolExecutionContext context, CancellationToken ct)
    {
        var processId = root.GetString("process_id");
        if (string.IsNullOrWhiteSpace(processId))
            return "Error: process_id is required.";

        return await _manager.KillAsync(processId, context.Session.Id, ct)
            ? $"Process {processId} terminated."
            : $"Error: process '{processId}' was not found.";
    }
}
