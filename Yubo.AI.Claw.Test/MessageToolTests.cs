using System.Text.Json;

namespace Yubo.AI.Claw.Tests;

public class MessageToolTests
{
    // ── 元数据 ─────────────────────────────────────────────

    [Fact]
    public void MessageTool_MetaDataCorrect()
    {
        var tool = MakeTool();

        Assert.Equal("message", tool.Name);
        Assert.NotEmpty(tool.Description);
        Assert.NotEmpty(tool.ParameterSchema);
    }

    // ── 无上下文时返回错误 ─────────────────────────────────

    [Fact]
    public async Task ExecuteAsync_WithoutContext_ReturnsError()
    {
        var tool = MakeTool();

        var result = await tool.ExecuteAsync("{}", CancellationToken.None);
        Assert.Contains("error", result.ToLowerInvariant());
    }

    // ── send: 发送消息 ─────────────────────────────────────

    [Fact]
    public async Task Send_DispatchesMessage()
    {
        var sent = new List<OutboundMessage>();
        var tool = MakeTool(msg =>
        {
            sent.Add(msg);
            return ValueTask.CompletedTask;
        });
        var ctx = MakeContext();

        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "send", channel_id = "feishu", recipient_id = "user-123", text = "Hello!" }),
            ctx, CancellationToken.None);

        Assert.Contains("sent", result.ToLowerInvariant());
        Assert.Single(sent);
        Assert.Equal("feishu", sent[0].ChannelId);
        Assert.Equal("user-123", sent[0].RecipientId);
        Assert.Equal("Hello!", sent[0].Text);
    }

    // ── send: 带 session_id 自动关联 ───────────────────────

    [Fact]
    public async Task Send_IncludesSessionId()
    {
        var sent = new List<OutboundMessage>();
        var tool = MakeTool(msg =>
        {
            sent.Add(msg);
            return ValueTask.CompletedTask;
        });
        var ctx = MakeContext();

        await tool.ExecuteAsync(
            MakeJson(new { action = "send", channel_id = "feishu", recipient_id = "user-456", text = "Test" }),
            ctx, CancellationToken.None);

        Assert.Equal(ctx.Session.Id, sent[0].SessionId);
    }

    // ── send: 缺少 channel_id ──────────────────────────────

    [Fact]
    public async Task Send_MissingChannelId_ReturnsError()
    {
        var tool = MakeTool();
        var ctx = MakeContext();

        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "send", recipient_id = "user-1", text = "Hi" }),
            ctx, CancellationToken.None);

        Assert.Contains("error", result.ToLowerInvariant());
    }

    // ── send: 缺少 recipient_id ────────────────────────────

    [Fact]
    public async Task Send_MissingRecipientId_ReturnsError()
    {
        var tool = MakeTool();
        var ctx = MakeContext();

        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "send", channel_id = "feishu", text = "Hi" }),
            ctx, CancellationToken.None);

        Assert.Contains("error", result.ToLowerInvariant());
    }

    // ── send: 缺少 text ────────────────────────────────────

    [Fact]
    public async Task Send_MissingText_ReturnsError()
    {
        var tool = MakeTool();
        var ctx = MakeContext();

        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "send", channel_id = "feishu", recipient_id = "user-1" }),
            ctx, CancellationToken.None);

        Assert.Contains("error", result.ToLowerInvariant());
    }

    // ── 治理描述符：send 需要审批 ──────────────────────────

    [Fact]
    public void ResolveActionDescriptor_Send_RequiresApproval()
    {
        var tool = MakeTool();
        var descriptor = tool.ResolveActionDescriptor(
            """{"action":"send","channel_id":"feishu","recipient_id":"u1","text":"hi"}""");

        Assert.True(descriptor.RequiresApproval);
        Assert.True(descriptor.IsMutation);
    }

    // ── 未知 action ────────────────────────────────────────

    [Fact]
    public async Task UnknownAction_ReturnsError()
    {
        var tool = MakeTool();
        var ctx = MakeContext();

        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "broadcast" }), ctx, CancellationToken.None);

        Assert.Contains("error", result.ToLowerInvariant());
    }

    // ── 辅助方法 ────────────────────────────────────────────

    private static MessageTool MakeTool(Func<OutboundMessage, ValueTask>? sendFunc = null)
    {
        sendFunc ??= _ => ValueTask.CompletedTask;
        return new MessageTool(sendFunc);
    }

    private static ToolExecutionContext MakeContext()
    {
        return new ToolExecutionContext
        {
            Session = new Session("test-channel", "test-sender"),
            ToolName = "message",
            ArgumentsJson = "{}"
        };
    }

    private static string MakeJson(object obj) => JsonSerializer.Serialize(obj);
}
