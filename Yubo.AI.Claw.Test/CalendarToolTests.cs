using System.Text.Json;

namespace Yubo.AI.Claw.Tests;

public class CalendarToolTests
{
    // ── 元数据 ─────────────────────────────────────────────

    [Fact]
    public void CalendarTool_MetaDataCorrect()
    {
        var tool = new CalendarTool();

        Assert.Equal("calendar", tool.Name);
        Assert.NotEmpty(tool.Description);
        Assert.NotEmpty(tool.ParameterSchema);
    }

    // ── 无凭据时返回错误 ───────────────────────────────────

    [Fact]
    public async Task ExecuteAsync_NoCredentials_ReturnsError()
    {
        var tool = new CalendarTool(new CalendarConfig());
        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "list" }), CancellationToken.None);

        Assert.Contains("error", result.ToLowerInvariant());
    }

    // ── 缺少 action ───────────────────────────────────────

    [Fact]
    public async Task ExecuteAsync_MissingAction_ReturnsError()
    {
        var tool = new CalendarTool(new CalendarConfig { ServiceAccountJson = "{}" });
        var result = await tool.ExecuteAsync("{}", CancellationToken.None);

        Assert.Contains("error", result.ToLowerInvariant());
    }

    // ── list: 缺少时间范围参数时使用默认值 ─────────────────

    [Fact(Skip = "需要 Google Calendar 服务账号凭据")]
    public async Task List_ReturnsUpcomingEvents()
    {
        var tool = MakeToolWithCredentials();
        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "list" }), CancellationToken.None);

        Assert.DoesNotContain("error", result.ToLowerInvariant());
    }

    // ── create: 缺少必要参数 ───────────────────────────────

    [Fact]
    public async Task Create_MissingSummary_ReturnsError()
    {
        var tool = new CalendarTool(new CalendarConfig { ServiceAccountJson = "{}" });
        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "create", start = "2026-01-01T10:00:00", end = "2026-01-01T11:00:00" }),
            CancellationToken.None);

        Assert.Contains("error", result.ToLowerInvariant());
    }

    [Fact]
    public async Task Create_MissingStart_ReturnsError()
    {
        var tool = new CalendarTool(new CalendarConfig { ServiceAccountJson = "{}" });
        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "create", summary = "Test Meeting" }),
            CancellationToken.None);

        Assert.Contains("error", result.ToLowerInvariant());
    }

    // ── update: 缺少 event_id ──────────────────────────────

    [Fact]
    public async Task Update_MissingEventId_ReturnsError()
    {
        var tool = new CalendarTool(new CalendarConfig { ServiceAccountJson = "{}" });
        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "update", summary = "Updated" }),
            CancellationToken.None);

        Assert.Contains("error", result.ToLowerInvariant());
    }

    // ── delete: 缺少 event_id ──────────────────────────────

    [Fact]
    public async Task Delete_MissingEventId_ReturnsError()
    {
        var tool = new CalendarTool(new CalendarConfig { ServiceAccountJson = "{}" });
        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "delete" }),
            CancellationToken.None);

        Assert.Contains("error", result.ToLowerInvariant());
    }

    // ── 未知 action ────────────────────────────────────────

    [Fact]
    public async Task UnknownAction_ReturnsError()
    {
        var tool = new CalendarTool(new CalendarConfig { ServiceAccountJson = "{}" });
        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "teleport" }),
            CancellationToken.None);

        Assert.Contains("error", result.ToLowerInvariant());
    }

    // ── 治理描述符 ─────────────────────────────────────────

    [Fact]
    public void ResolveActionDescriptor_Create_RequiresApproval()
    {
        var tool = new CalendarTool();
        var descriptor = tool.ResolveActionDescriptor(
            """{"action":"create","summary":"Meeting"}""");

        Assert.True(descriptor.IsMutation);
        Assert.True(descriptor.RequiresApproval);
    }

    [Fact]
    public void ResolveActionDescriptor_List_NotMutation()
    {
        var tool = new CalendarTool();
        var descriptor = tool.ResolveActionDescriptor(
            """{"action":"list"}""");

        Assert.False(descriptor.IsMutation);
        Assert.False(descriptor.RequiresApproval);
    }

    // ── 辅助方法 ────────────────────────────────────────────

    private static CalendarTool MakeToolWithCredentials()
    {
        var json = Environment.GetEnvironmentVariable("GOOGLE_SERVICE_ACCOUNT_JSON");
        return new CalendarTool(new CalendarConfig
        {
            ServiceAccountJson = json ?? "",
            CalendarId = Environment.GetEnvironmentVariable("GOOGLE_CALENDAR_ID") ?? "primary"
        });
    }

    private static string MakeJson(object obj) => JsonSerializer.Serialize(obj);
}
