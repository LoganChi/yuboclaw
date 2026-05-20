namespace Yubo.AI.Claw.Tests;

public class ProcessToolTests
{
    private readonly ProcessManager _manager = new();

    private static ToolExecutionContext MakeContext(Session session)
        => new() { Session = session, ToolName = "process", ArgumentsJson = "{}" };

    [Fact]
    public void ProcessTool_MetaDataCorrect()
    {
        var config = new ToolingConfig { AllowShell = true };
        var tool = new ProcessTool(_manager, config);

        Assert.Equal("process", tool.Name);
        Assert.NotEmpty(tool.Description);
        Assert.Contains("action", tool.ParameterSchema);
    }

    [Fact]
    public async Task ProcessTool_Start_ReturnsProcessId()
    {
        var config = new ToolingConfig { AllowShell = true };
        var tool = new ProcessTool(_manager, config);
        var context = MakeContext(new Session("test", "user1"));

        var args = """{"action":"start","command":"echo hello"}""";
        var result = await tool.ExecuteAsync(args, context, CancellationToken.None);

        Assert.Contains("Started process", result);
    }

    [Fact]
    public async Task ProcessTool_Poll_ReturnsStatus()
    {
        var config = new ToolingConfig { AllowShell = true };
        var tool = new ProcessTool(_manager, config);
        var context = MakeContext(new Session("test", "user1"));

        var startResult = await tool.ExecuteAsync("""{"action":"start","command":"echo hello"}""", context, CancellationToken.None);
        var processId = ExtractProcessId(startResult);
        Assert.NotNull(processId);

        var pollResult = await tool.ExecuteAsync($$"""{"action":"poll","process_id":"{{processId}}"}""", context, CancellationToken.None);
        Assert.Contains(processId, pollResult);
    }

    [Fact]
    public async Task ProcessTool_List_ReturnsProcesses()
    {
        var config = new ToolingConfig { AllowShell = true };
        var tool = new ProcessTool(_manager, config);
        var context = MakeContext(new Session("test", "user1"));

        await tool.ExecuteAsync("""{"action":"start","command":"ping -n 10 127.0.0.1"}""", context, CancellationToken.None);

        var listResult = await tool.ExecuteAsync("""{"action":"list"}""", context, CancellationToken.None);
        Assert.DoesNotContain("No background processes", listResult);

        // Cleanup
        var processId = ExtractProcessId(listResult);
        if (processId is not null)
        {
            await tool.ExecuteAsync($$"""{"action":"kill","process_id":"{{processId.Split(' ')[0]}}"}""", context, CancellationToken.None);
        }
    }

    [Fact]
    public async Task ProcessTool_Kill_TerminatesProcess()
    {
        var config = new ToolingConfig { AllowShell = true };
        var tool = new ProcessTool(_manager, config);
        var context = MakeContext(new Session("test", "user1"));

        var startResult = await tool.ExecuteAsync("""{"action":"start","command":"ping -n 60 127.0.0.1"}""", context, CancellationToken.None);
        var processId = ExtractProcessId(startResult);

        var killResult = await tool.ExecuteAsync($$"""{"action":"kill","process_id":"{{processId}}"}""", context, CancellationToken.None);
        Assert.Contains("terminated", killResult);
    }

    [Fact]
    public async Task ProcessTool_UnknownAction_ReturnsError()
    {
        var config = new ToolingConfig { AllowShell = true };
        var tool = new ProcessTool(_manager, config);
        var context = MakeContext(new Session("test", "user1"));

        var result = await tool.ExecuteAsync("""{"action":"invalid"}""", context, CancellationToken.None);
        Assert.Contains("Unknown action", result);
    }

    [Fact]
    public async Task ProcessTool_Start_QuickExitProcess()
    {
        var config = new ToolingConfig { AllowShell = true };
        var tool = new ProcessTool(_manager, config);
        var context = MakeContext(new Session("test", "user1"));

        var startResult = await tool.ExecuteAsync("""{"action":"start","command":"echo done"}""", context, CancellationToken.None);
        Assert.Contains("Started process", startResult);

        var processId = ExtractProcessId(startResult);
        var waitResult = await tool.ExecuteAsync($$"""{"action":"wait","process_id":"{{processId}}"}""", context, CancellationToken.None);
        Assert.Contains("completed", waitResult);
    }

    [Fact]
    public async Task ProcessTool_Log_ReturnsOutput()
    {
        var config = new ToolingConfig { AllowShell = true };
        var tool = new ProcessTool(_manager, config);
        var context = MakeContext(new Session("test", "user1"));

        var startResult = await tool.ExecuteAsync("""{"action":"start","command":"echo hello_world"}""", context, CancellationToken.None);
        var processId = ExtractProcessId(startResult);

        await Task.Delay(500);

        var logResult = await tool.ExecuteAsync($$"""{"action":"log","process_id":"{{processId}}"}""", context, CancellationToken.None);
        Assert.Contains("hello_world", logResult);
    }

    [Fact]
    public async Task ProcessTool_NoContext_ReturnsError()
    {
        var config = new ToolingConfig { AllowShell = true };
        var tool = new ProcessTool(_manager, config);

        var result = await tool.ExecuteAsync("""{"action":"start","command":"echo"}""", CancellationToken.None);
        Assert.Contains("requires", result);
    }

    [Fact]
    public async Task ProcessTool_ShellDisabled_ReturnsError()
    {
        var config = new ToolingConfig { AllowShell = false };
        var tool = new ProcessTool(_manager, config);
        var context = MakeContext(new Session("test", "user1"));

        var result = await tool.ExecuteAsync("""{"action":"start","command":"echo"}""", context, CancellationToken.None);
        Assert.Contains("disabled", result);
    }

    private static string? ExtractProcessId(string output)
    {
        var prefix = "Started process ";
        var idx = output.IndexOf(prefix, StringComparison.Ordinal);
        if (idx < 0) return null;
        var after = output[(idx + prefix.Length)..];
        var nlIdx = after.IndexOf('\n');
        var id = nlIdx > 0 ? after[..nlIdx].Trim() : after.Trim();
        return string.IsNullOrEmpty(id) ? null : id;
    }
}
