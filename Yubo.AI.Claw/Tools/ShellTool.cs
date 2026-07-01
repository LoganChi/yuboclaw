using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Yubo.AI.Claw;

/// <summary>
/// 执行 Shell 命令。支持超时、输出截断、变更声明。
/// </summary>
public sealed class ShellTool : ITool, IToolActionDescriptorProvider
{
    private readonly ToolingConfig _config;

    public ShellTool(ToolingConfig config) => _config = config;

    public string Name => "shell";
    public string Description => OperatingSystem.IsWindows()
        ? "Execute a PowerShell command on Windows. IMPORTANT: Use PowerShell syntax only — $env:VAR for env vars, Select-String instead of grep, Get-Command instead of which. Do NOT use Unix commands (grep, tail, which, ls, 2>/dev/null, &&, ||). Chain commands with semicolons. Do NOT use this tool for image generation — use the image_gen tool instead."
        : "Execute a shell command on the local machine (bash/sh). Do NOT use this tool for image generation — use the image_gen tool instead.";
    public string ParameterSchema =>
        """{"type":"object","properties":{"command":{"type":"string","description":"The shell command to execute"},"timeout_seconds":{"type":"integer","description":"Timeout in seconds (default 30)"}},"required":["command"]}""";

    public ToolActionDescriptor ResolveActionDescriptor(string argumentsJson) =>
        new() { IsMutation = true, RequiresApproval = true, Summary = "Execute shell command" };

    public async ValueTask<string> ExecuteAsync(string argumentsJson, CancellationToken ct)
    {
        if (!_config.AllowShell)
            return "Error: Shell execution is disabled by configuration.";

        using var doc = JsonDocument.Parse(argumentsJson);
        var command = doc.RootElement.GetProperty("command").GetString()!;
        var timeoutSec = doc.RootElement.TryGetProperty("timeout_seconds", out var ts)
            ? ts.GetInt32() : _config.ShellTimeoutSeconds;
        timeoutSec = Math.Clamp(timeoutSec, 1, 600);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(timeoutSec));

        var isWindows = OperatingSystem.IsWindows();
        var psi = new ProcessStartInfo
        {
            FileName = isWindows ? "powershell.exe" : "/bin/sh",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            // 子进程内部输出编码（PowerShell 端的 [Console]::OutputEncoding = UTF8）只是问题的一半；
            // C# 端读 stdout/stderr 默认按系统 ANSI（中文 Windows = GBK）解码，仍会乱码。
            // 必须两端都对齐 UTF-8，才能保证中文输出（git log 中文提交、dir 中文文件名等）正确。
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        if (isWindows)
        {
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-Command");
            psi.ArgumentList.Add("$OutputEncoding = [Console]::OutputEncoding = [Text.Encoding]::UTF8; " + command);
        }
        else
        {
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add(command);
        }

        using var process = Process.Start(psi)!;
        using var _ = cts.Token.Register(() =>
        {
            try { process.Kill(entireProcessTree: true); } catch { }
        });

        const int maxOutput = 65536;
        var stdoutTask = ReadCappedAsync(process.StandardOutput, maxOutput, cts.Token);
        var stderrTask = ReadCappedAsync(process.StandardError, maxOutput, cts.Token);

        try
        {
            await process.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            return "[exit: timeout]\n[truncated]";
        }

        var stdout = await stdoutTask;
        var stderr = await stderrTask;

        var output = string.IsNullOrEmpty(stderr) ? stdout : $"{stdout}\n[stderr]: {stderr}";
        return $"[exit: {process.ExitCode}]\n{output}";
    }

    private static async Task<string> ReadCappedAsync(StreamReader reader, int maxChars, CancellationToken ct)
    {
        var sb = new StringBuilder();
        var buffer = new char[4096];
        while (sb.Length < maxChars)
        {
            var read = await reader.ReadAsync(buffer, ct);
            if (read == 0) break;
            sb.Append(buffer, 0, Math.Min(read, maxChars - sb.Length));
        }
        return sb.ToString();
    }
}
