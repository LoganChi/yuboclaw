using System.Text.Json;

namespace Yubo.AI.Claw.Tests;

public class BrowserToolTests
{
    // ── 元数据 ─────────────────────────────────────────────

    [Fact]
    public void BrowserTool_MetaDataCorrect()
    {
        var tool = new BrowserTool();

        Assert.Equal("browser", tool.Name);
        Assert.NotEmpty(tool.Description);
        Assert.NotEmpty(tool.ParameterSchema);
    }

    // ── 无上下文时返回错误 ─────────────────────────────────

    [Fact]
    public async Task ExecuteAsync_WithoutContext_ReturnsError()
    {
        var tool = new BrowserTool();

        var result = await tool.ExecuteAsync("{}", CancellationToken.None);
        Assert.Contains("error", result.ToLowerInvariant());
    }

    // ── navigate: 导航并提取内容 ──────────────────────────

    [Fact(Skip = "需要 Playwright 浏览器二进制安装")]
    public async Task Navigate_ReturnsPageContent()
    {
        var tool = new BrowserTool();
        var ctx = MakeContext();

        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "navigate", url = "https://example.com" }),
            ctx, CancellationToken.None);

        Assert.DoesNotContain("error", result.ToLowerInvariant());
        Assert.Contains("example", result.ToLowerInvariant());
    }

    // ── navigate: 缺少 url ────────────────────────────────

    [Fact]
    public async Task Navigate_MissingUrl_ReturnsError()
    {
        var tool = new BrowserTool();
        var ctx = MakeContext();

        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "navigate" }),
            ctx, CancellationToken.None);

        Assert.Contains("error", result.ToLowerInvariant());
    }

    // ── navigate: 无效 URL ─────────────────────────────────

    [Fact]
    public async Task Navigate_InvalidUrl_ReturnsError()
    {
        var tool = new BrowserTool();
        var ctx = MakeContext();

        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "navigate", url = "not-a-url" }),
            ctx, CancellationToken.None);

        Assert.Contains("error", result.ToLowerInvariant());
    }

    // ── screenshot: 截图 ──────────────────────────────────

    [Fact(Skip = "需要 Playwright 浏览器二进制安装")]
    public async Task Screenshot_ReturnsBase64Image()
    {
        var tool = new BrowserTool();
        var ctx = MakeContext();

        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "screenshot", url = "https://example.com" }),
            ctx, CancellationToken.None);

        Assert.DoesNotContain("error", result.ToLowerInvariant());
        // 截图返回 base64 编码的图片数据
        var doc = JsonDocument.Parse(result);
        Assert.True(doc.RootElement.TryGetProperty("screenshot", out _));
    }

    // ── click: 点击元素 ───────────────────────────────────

    [Fact(Skip = "需要 Playwright 浏览器二进制安装")]
    public async Task Click_ExecutesSuccessfully()
    {
        var tool = new BrowserTool();
        var ctx = MakeContext();

        // 先导航再点击
        var navResult = await tool.ExecuteAsync(
            MakeJson(new { action = "navigate", url = "https://example.com" }),
            ctx, CancellationToken.None);

        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "click", selector = "a" }),
            ctx, CancellationToken.None);

        Assert.DoesNotContain("error", result.ToLowerInvariant());
    }

    // ── click: 缺少 selector ──────────────────────────────

    [Fact]
    public async Task Click_MissingSelector_ReturnsError()
    {
        var tool = new BrowserTool();
        var ctx = MakeContext();

        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "click" }),
            ctx, CancellationToken.None);

        Assert.Contains("error", result.ToLowerInvariant());
    }

    // ── fill: 填写表单 ────────────────────────────────────

    [Fact(Skip = "需要 Playwright 浏览器二进制安装")]
    public async Task Fill_ExecutesSuccessfully()
    {
        var tool = new BrowserTool();
        var ctx = MakeContext();

        await tool.ExecuteAsync(
            MakeJson(new { action = "navigate", url = "https://example.com" }),
            ctx, CancellationToken.None);

        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "fill", selector = "input", value = "test query" }),
            ctx, CancellationToken.None);

        Assert.DoesNotContain("error", result.ToLowerInvariant());
    }

    // ── fill: 缺少参数 ────────────────────────────────────

    [Fact]
    public async Task Fill_MissingSelector_ReturnsError()
    {
        var tool = new BrowserTool();
        var ctx = MakeContext();

        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "fill", value = "test" }),
            ctx, CancellationToken.None);

        Assert.Contains("error", result.ToLowerInvariant());
    }

    // ── extract: 提取内容 ─────────────────────────────────

    [Fact(Skip = "需要 Playwright 浏览器二进制安装")]
    public async Task Extract_ReturnsTextContent()
    {
        var tool = new BrowserTool();
        var ctx = MakeContext();

        await tool.ExecuteAsync(
            MakeJson(new { action = "navigate", url = "https://example.com" }),
            ctx, CancellationToken.None);

        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "extract", selector = "h1" }),
            ctx, CancellationToken.None);

        Assert.DoesNotContain("error", result.ToLowerInvariant());
    }

    // ── close: 关闭浏览器 ─────────────────────────────────

    [Fact(Skip = "需要 Playwright 浏览器二进制安装")]
    public async Task Close_ClosesBrowser()
    {
        var tool = new BrowserTool();
        var ctx = MakeContext();

        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "close" }),
            ctx, CancellationToken.None);

        Assert.Contains("closed", result.ToLowerInvariant());
    }

    // ── 未知 action ────────────────────────────────────────

    [Fact]
    public async Task UnknownAction_ReturnsError()
    {
        var tool = new BrowserTool();
        var ctx = MakeContext();

        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "download" }),
            ctx, CancellationToken.None);

        Assert.Contains("error", result.ToLowerInvariant());
    }

    // ── 辅助方法 ────────────────────────────────────────────

    private static ToolExecutionContext MakeContext()
    {
        return new ToolExecutionContext
        {
            Session = new Session("test-channel", "test-sender"),
            ToolName = "browser",
            ArgumentsJson = "{}"
        };
    }

    private static string MakeJson(object obj) => JsonSerializer.Serialize(obj);
}
