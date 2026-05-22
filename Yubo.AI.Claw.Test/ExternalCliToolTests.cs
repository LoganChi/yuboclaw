using System.Text.Json;

namespace Yubo.AI.Claw.Tests;

public class ExternalCliToolTests
{
    // ── 元数据 ─────────────────────────────────────────────

    [Fact]
    public void ExternalCliTool_MetaDataCorrect()
    {
        var tool = MakeTool(["echo"]);

        Assert.Equal("external_cli", tool.Name);
        Assert.NotEmpty(tool.Description);
        Assert.NotEmpty(tool.ParameterSchema);
    }

    // ── 无上下文时返回错误 ─────────────────────────────────

    [Fact]
    public async Task ExecuteAsync_WithoutContext_ReturnsError()
    {
        var tool = MakeTool(["echo"]);

        var result = await tool.ExecuteAsync("{}", CancellationToken.None);
        Assert.Contains("error", result.ToLowerInvariant());
    }

    // ── run: 执行允许列表中的命令 ──────────────────────────

    [Fact]
    public async Task Run_AllowedCommand_ExecutesSuccessfully()
    {
        var tool = MakeTool(["echo"]);
        var ctx = MakeContext();

        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "run", command = "echo hello world" }),
            ctx, CancellationToken.None);

        Assert.Contains("hello world", result);
    }

    // ── run: 拒绝不在允许列表中的命令 ─────────────────────

    [Fact]
    public async Task Run_DisallowedCommand_ReturnsError()
    {
        var tool = MakeTool(["echo"]); // 只允许 echo
        var ctx = MakeContext();

        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "run", command = "del /f important.dat" }),
            ctx, CancellationToken.None);

        Assert.Contains("not allowed", result.ToLowerInvariant());
    }

    // ── run: 缺少 command ──────────────────────────────────

    [Fact]
    public async Task Run_MissingCommand_ReturnsError()
    {
        var tool = MakeTool(["echo"]);
        var ctx = MakeContext();

        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "run" }),
            ctx, CancellationToken.None);

        Assert.Contains("error", result.ToLowerInvariant());
    }

    // ── run: 空命令 ────────────────────────────────────────

    [Fact]
    public async Task Run_EmptyCommand_ReturnsError()
    {
        var tool = MakeTool(["echo"]);
        var ctx = MakeContext();

        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "run", command = "" }),
            ctx, CancellationToken.None);

        Assert.Contains("error", result.ToLowerInvariant());
    }

    // ── 允许列表前缀匹配 ──────────────────────────────────

    [Fact]
    public async Task Run_PrefixMatch_Allowed()
    {
        // 允许 "git" 前缀，应允许 git status、git log 等
        var tool = MakeTool(["git"]);
        var ctx = MakeContext();

        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "run", command = "git --version" }),
            ctx, CancellationToken.None);

        Assert.Contains("git", result.ToLowerInvariant());
        Assert.DoesNotContain("not allowed", result.ToLowerInvariant());
    }

    // ── 治理描述符 ─────────────────────────────────────────

    [Fact]
    public void ResolveActionDescriptor_Run_IsMutationAndRequiresApproval()
    {
        var tool = MakeTool(["echo"]);
        var descriptor = tool.ResolveActionDescriptor(
            """{"action":"run","command":"echo hi"}""");

        Assert.True(descriptor.IsMutation);
        Assert.True(descriptor.RequiresApproval);
    }

    // ── 未知 action ────────────────────────────────────────

    [Fact]
    public async Task UnknownAction_ReturnsError()
    {
        var tool = MakeTool(["echo"]);
        var ctx = MakeContext();

        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "install" }),
            ctx, CancellationToken.None);

        Assert.Contains("error", result.ToLowerInvariant());
    }

    // ── 辅助方法 ────────────────────────────────────────────

    private static ExternalCliTool MakeTool(string[] allowedCommands)
    {
        var config = new ToolingConfig { AllowShell = true };
        var manager = new ProcessManager();
        return new ExternalCliTool(allowedCommands, manager, config);
    }

    private static ToolExecutionContext MakeContext()
    {
        return new ToolExecutionContext
        {
            Session = new Session("test-channel", "test-sender"),
            ToolName = "external_cli",
            ArgumentsJson = "{}"
        };
    }

    private static string MakeJson(object obj) => JsonSerializer.Serialize(obj);
}
