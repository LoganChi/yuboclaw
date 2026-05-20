using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;

namespace Yubo.AI.Claw;

/// <summary>
/// 后台进程管理器。管理进程池，每个进程关联到 Session ID。
/// 支持输出缓冲、超时自动终止。
/// </summary>
public sealed class ProcessManager
{
    private readonly ConcurrentDictionary<string, ManagedProcess> _processes = new(StringComparer.Ordinal);

    public ManagedProcessHandle Start(string command, string ownerSessionId, string? workingDirectory = null, int timeoutSeconds = 180)
    {
        var processId = $"proc-{Guid.NewGuid():N}"[..13];

        var psi = new ProcessStartInfo
        {
            FileName = OperatingSystem.IsWindows() ? "cmd.exe" : "/bin/sh",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        if (OperatingSystem.IsWindows())
        {
            psi.ArgumentList.Add("/c");
            psi.ArgumentList.Add(command);
        }
        else
        {
            psi.ArgumentList.Add("-lc");
            psi.ArgumentList.Add(command);
        }

        if (!string.IsNullOrEmpty(workingDirectory) && Directory.Exists(workingDirectory))
            psi.WorkingDirectory = workingDirectory;

        var process = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start process.");

        var managed = new ManagedProcess(processId, process, ownerSessionId, command, timeoutSeconds);
        _processes[processId] = managed;

        // 异步读取输出到缓冲区
        _ = managed.StartReadingAsync();

        return new ManagedProcessHandle
        {
            ProcessId = processId,
            CommandPreview = command.Length > 80 ? command[..80] + "..." : command
        };
    }

    public ProcessStatus? GetStatus(string processId, string ownerSessionId)
    {
        if (!_processes.TryGetValue(processId, out var mp))
            return null;
        if (mp.OwnerSessionId != ownerSessionId)
            return null;

        return new ProcessStatus
        {
            ProcessId = processId,
            State = mp.Process.HasExited ? "completed" : "running",
            ExitCode = mp.Process.HasExited ? mp.Process.ExitCode : null,
            StdoutBytes = mp.StdoutBuilder.Length,
            StderrBytes = mp.StderrBuilder.Length
        };
    }

    public ProcessLog? ReadLog(string processId, string ownerSessionId, int stdoutOffset = 0, int stderrOffset = 0, int maxChars = 8192)
    {
        if (!_processes.TryGetValue(processId, out var mp))
            return null;
        if (mp.OwnerSessionId != ownerSessionId)
            return null;

        var stdout = mp.StdoutBuilder.ToString();
        var stderr = mp.StderrBuilder.ToString();

        stdout = stdout.Length > stdoutOffset ? stdout[stdoutOffset..] : "";
        stderr = stderr.Length > stderrOffset ? stderr[stderrOffset..] : "";

        if (stdout.Length > maxChars)
            stdout = stdout[..maxChars];
        if (stderr.Length > maxChars)
            stderr = stderr[..maxChars];

        return new ProcessLog
        {
            Stdout = stdout,
            Stderr = stderr,
            NextStdoutOffset = mp.StdoutBuilder.Length,
            NextStderrOffset = mp.StderrBuilder.Length
        };
    }

    public async Task<ProcessStatus?> WaitForExitAsync(string processId, string ownerSessionId, CancellationToken ct)
    {
        if (!_processes.TryGetValue(processId, out var mp))
            return null;
        if (mp.OwnerSessionId != ownerSessionId)
            return null;

        await mp.Process.WaitForExitAsync(ct);

        return new ProcessStatus
        {
            ProcessId = processId,
            State = "completed",
            ExitCode = mp.Process.ExitCode,
            StdoutBytes = mp.StdoutBuilder.Length,
            StderrBytes = mp.StderrBuilder.Length
        };
    }

    public async Task<bool> KillAsync(string processId, string ownerSessionId, CancellationToken ct)
    {
        if (!_processes.TryGetValue(processId, out var mp))
            return false;
        if (mp.OwnerSessionId != ownerSessionId)
            return false;

        try
        {
            mp.Process.Kill(entireProcessTree: true);
            await mp.Process.WaitForExitAsync(ct);
        }
        catch { }

        _processes.TryRemove(processId, out _);
        return true;
    }

    public List<ProcessListItem> List(string ownerSessionId)
    {
        return _processes.Values
            .Where(p => p.OwnerSessionId == ownerSessionId)
            .Select(p => new ProcessListItem
            {
                ProcessId = p.ProcessId,
                State = p.Process.HasExited ? "completed" : "running",
                CommandPreview = p.Command.Length > 60 ? p.Command[..60] + "..." : p.Command
            })
            .ToList();
    }
}

public sealed class ManagedProcessHandle
{
    public required string ProcessId { get; init; }
    public required string CommandPreview { get; init; }
}

public sealed class ProcessStatus
{
    public required string ProcessId { get; init; }
    public required string State { get; init; }
    public int? ExitCode { get; init; }
    public int StdoutBytes { get; init; }
    public int StderrBytes { get; init; }
}

public sealed class ProcessLog
{
    public required string Stdout { get; init; }
    public required string Stderr { get; init; }
    public int NextStdoutOffset { get; init; }
    public int NextStderrOffset { get; init; }
}

public sealed class ProcessListItem
{
    public required string ProcessId { get; init; }
    public required string State { get; init; }
    public required string CommandPreview { get; init; }
}

internal sealed class ManagedProcess(string processId, Process process, string ownerSessionId, string command, int timeoutSeconds)
{
    public string ProcessId { get; } = processId;
    public Process Process { get; } = process;
    public string OwnerSessionId { get; } = ownerSessionId;
    public string Command { get; } = command;
    public StringBuilder StdoutBuilder { get; } = new();
    public StringBuilder StderrBuilder { get; } = new();

    public async Task StartReadingAsync()
    {
        var stdoutTask = ReadStreamAsync(Process.StandardOutput, StdoutBuilder);
        var stderrTask = ReadStreamAsync(Process.StandardError, StderrBuilder);

        _ = Task.Run(async () =>
        {
            await Task.WhenAll(stdoutTask, stderrTask);

            // 超时自动清理
            if (!Process.HasExited)
            {
                await Task.Delay(TimeSpan.FromSeconds(timeoutSeconds));
                try { Process.Kill(entireProcessTree: true); } catch { }
            }
        }, CancellationToken.None);
    }

    private static async Task ReadStreamAsync(StreamReader reader, StringBuilder sb)
    {
        var buffer = new char[4096];
        int read;
        while ((read = await reader.ReadAsync(buffer.AsMemory())) > 0)
        {
            lock (sb)
            {
                sb.Append(buffer, 0, read);
            }
        }
    }
}
