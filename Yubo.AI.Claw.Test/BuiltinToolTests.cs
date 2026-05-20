namespace Yubo.AI.Claw.Tests;

public class BuiltinToolTests
{
    // ── ToolPathPolicy 测试 ────────────────────────────────────

    [Fact]
    public void ToolPathPolicy_AllowedReadPath_Passes()
    {
        var config = new ToolingConfig { AllowedReadRoots = [Path.GetTempPath()] };
        var testPath = Path.Combine(Path.GetTempPath(), "test.txt");
        Assert.True(ToolPathPolicy.IsReadAllowed(config, testPath));
    }

    [Fact]
    public void ToolPathPolicy_BlockedPath_Fails()
    {
        var config = new ToolingConfig { AllowedReadRoots = [Path.GetTempPath()] };
        var blockedPath = OperatingSystem.IsWindows()
            ? @"C:\Windows\System32\config\sam"
            : "/etc/shadow";
        Assert.False(ToolPathPolicy.IsReadAllowed(config, blockedPath));
    }

    [Fact]
    public void ToolPathPolicy_WildcardAllowsAll()
    {
        var config = new ToolingConfig { AllowedReadRoots = ["*"] };
        Assert.True(ToolPathPolicy.IsReadAllowed(config, "/any/path/file.txt"));
    }

    // ── FileReadTool 测试 ──────────────────────────────────────

    [Fact]
    public async Task FileReadTool_ReadsExistingFile_ReturnsContent()
    {
        var tempFile = Path.GetTempFileName();
        await File.WriteAllTextAsync(tempFile, "Hello from test file!");

        try
        {
            var tool = new FileReadTool(new ToolingConfig());
            var result = await tool.ExecuteAsync(
                $"{{\"path\": \"{tempFile.Replace("\\", "/")}\"}}", CancellationToken.None);

            Assert.Contains("Hello from test file!", result);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task FileReadTool_NonexistentFile_ReturnsError()
    {
        var tool = new FileReadTool(new ToolingConfig());
        var result = await tool.ExecuteAsync(
            """{"path": "/nonexistent/path/file.txt"}""", CancellationToken.None);

        Assert.Contains("Error", result);
        Assert.Contains("not found", result);
    }

    [Fact]
    public async Task FileReadTool_BlockedPath_ReturnsError()
    {
        var config = new ToolingConfig { AllowedReadRoots = [Path.GetTempPath()] };
        var tool = new FileReadTool(config);
        var blockedPath = OperatingSystem.IsWindows()
            ? @"C:\Windows\System32\drivers\etc\hosts"
            : "/etc/hosts";

        var result = await tool.ExecuteAsync(
            $"{{\"path\": \"{blockedPath.Replace("\\", "/")}\"}}", CancellationToken.None);

        Assert.Contains("access denied", result);
    }

    // ── FileWriteTool 测试 ─────────────────────────────────────

    [Fact]
    public async Task FileWriteTool_WritesFile_ContentMatches()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"claw-test-{Guid.NewGuid():N}.txt");
        var config = new ToolingConfig { AllowedWriteRoots = [Path.GetTempPath()] };
        var tool = new FileWriteTool(config);

        try
        {
            var json = $"{{\"path\": \"{tempFile.Replace("\\", "/")}\", \"content\": \"Test content 42\"}}";
            var result = await tool.ExecuteAsync(json, CancellationToken.None);

            Assert.Contains("Wrote", result);
            Assert.True(File.Exists(tempFile));
            Assert.Equal("Test content 42", await File.ReadAllTextAsync(tempFile));
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task FileWriteTool_BlockedPath_ReturnsError()
    {
        var config = new ToolingConfig { AllowedWriteRoots = [Path.GetTempPath()] };
        var tool = new FileWriteTool(config);

        var result = await tool.ExecuteAsync(
            """{"path": "/etc/passwd", "content": "hacked"}""", CancellationToken.None);

        Assert.Contains("access denied", result);
    }

    [Fact]
    public void FileWriteTool_DeclaresMutationDescriptor()
    {
        var tool = new FileWriteTool(new ToolingConfig());
        var descriptor = tool.ResolveActionDescriptor("{}");
        Assert.True(descriptor.IsMutation);
        Assert.True(descriptor.RequiresApproval);
    }

    // ── WebFetchTool 测试 ──────────────────────────────────────

    [Fact]
    public async Task WebFetchTool_InvalidUrl_ReturnsError()
    {
        var tool = new WebFetchTool(new ToolingConfig());
        var result = await tool.ExecuteAsync(
            """{"url": "ftp://invalid"}""", CancellationToken.None);

        Assert.Contains("Error", result);
    }

    [Fact]
    public void WebFetchTool_ExtractTextFromHtml_StripsTags()
    {
        var html = "<html><head><title>Test</title></head><body><p>Hello <b>world</b></p></body></html>";
        var text = WebFetchTool.ExtractTextFromHtml(html);
        Assert.DoesNotContain("<", text);
        Assert.Contains("Hello", text);
        Assert.Contains("world", text);
    }

    // ── ShellTool 测试 ─────────────────────────────────────────

    [Fact]
    public async Task ShellTool_ExecutesCommand_ReturnsOutput()
    {
        var config = new ToolingConfig { AllowShell = true };
        var tool = new ShellTool(config);

        var cmd = OperatingSystem.IsWindows() ? "echo hello" : "echo hello";
        var result = await tool.ExecuteAsync(
            $"{{\"command\": \"{cmd}\"}}", CancellationToken.None);

        Assert.Contains("hello", result);
        Assert.Contains("[exit: 0]", result);
    }

    [Fact]
    public async Task ShellTool_DisabledByConfig_ReturnsError()
    {
        var config = new ToolingConfig { AllowShell = false };
        var tool = new ShellTool(config);

        var result = await tool.ExecuteAsync(
            """{"command": "echo test"}""", CancellationToken.None);

        Assert.Contains("disabled", result);
    }

    [Fact]
    public void ShellTool_DeclaresMutationDescriptor()
    {
        var tool = new ShellTool(new ToolingConfig());
        var descriptor = tool.ResolveActionDescriptor("{}");
        Assert.True(descriptor.IsMutation);
        Assert.True(descriptor.RequiresApproval);
    }
}
