using System.Text.Json;
using Microsoft.Playwright;

namespace Yubo.AI.Claw;

/// <summary>
/// 基于 Playwright 的无头浏览器工具。支持导航、点击、填写、截图、内容提取。
/// 每个 Session 拥有独立的浏览器上下文，避免状态污染。
/// </summary>
public sealed class BrowserTool : IToolWithContext, IAsyncDisposable
{
    private IPlaywright? _playwright;
    private IBrowser? _browser;
    private readonly Dictionary<string, IPage> _pages = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IBrowserContext> _contexts = new(StringComparer.Ordinal);

    public string Name => "browser";
    public string Description =>
        "Headless browser based on Playwright. Supports navigate, click, fill, screenshot, extract, and close actions.";
    public string ParameterSchema => """
        {
            "type": "object",
            "properties": {
                "action": {
                    "type": "string",
                    "enum": ["navigate", "click", "fill", "screenshot", "extract", "close"],
                    "description": "The action to perform"
                },
                "url": { "type": "string", "description": "URL to navigate to" },
                "selector": { "type": "string", "description": "CSS selector for click/fill/extract" },
                "value": { "type": "string", "description": "Value to fill (for fill action)" },
                "max_chars": { "type": "integer", "description": "Max characters to extract (default 8000)" }
            },
            "required": ["action"]
        }
        """;

    public ValueTask<string> ExecuteAsync(string argumentsJson, CancellationToken ct)
        => new(ToolJson.Error("browser requires execution context."));

    public async ValueTask<string> ExecuteAsync(string argumentsJson, ToolExecutionContext context, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
        var root = doc.RootElement;
        var action = root.GetString("action") ?? "";

        return action switch
        {
            "navigate" => await NavigateAsync(root, context, ct),
            "click" => await ClickAsync(root, context, ct),
            "fill" => await FillAsync(root, context, ct),
            "screenshot" => await ScreenshotAsync(root, context, ct),
            "extract" => await ExtractAsync(root, context, ct),
            "close" => await CloseAsync(context),
            _ => ToolJson.Error($"Unknown action '{action}'. Supported: navigate, click, fill, screenshot, extract, close")
        };
    }

    private async ValueTask<string> NavigateAsync(JsonElement root, ToolExecutionContext context, CancellationToken ct)
    {
        var url = root.GetString("url");
        if (string.IsNullOrWhiteSpace(url))
            return ToolJson.Error("'url' is required for navigate action.");

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != "http" && uri.Scheme != "https"))
            return ToolJson.Error($"Invalid URL: '{url}'. Only http/https URLs are supported.");

        var page = await GetOrCreatePageAsync(context);
        await page.GotoAsync(url, new PageGotoOptions { Timeout = 15000, WaitUntil = WaitUntilState.DOMContentLoaded });

        var title = await page.TitleAsync();
        var content = await page.InnerTextAsync("body");
        var maxChars = root.GetInt("max_chars") ?? 8000;
        if (content.Length > maxChars)
            content = content[..maxChars] + "...(truncated)";

        return ToolJson.Serialize(new { url, title, contentLength = content.Length, preview = content });
    }

    private async ValueTask<string> ClickAsync(JsonElement root, ToolExecutionContext context, CancellationToken ct)
    {
        var selector = root.GetString("selector");
        if (string.IsNullOrWhiteSpace(selector))
            return ToolJson.Error("'selector' is required for click action.");

        var page = await GetOrCreatePageAsync(context);
        await page.ClickAsync(selector, new PageClickOptions { Timeout = 5000 });

        return ToolJson.Serialize(new { action = "click", selector, status = "clicked" });
    }

    private async ValueTask<string> FillAsync(JsonElement root, ToolExecutionContext context, CancellationToken ct)
    {
        var selector = root.GetString("selector");
        if (string.IsNullOrWhiteSpace(selector))
            return ToolJson.Error("'selector' is required for fill action.");

        var value = root.GetString("value");
        if (string.IsNullOrWhiteSpace(value))
            return ToolJson.Error("'value' is required for fill action.");

        var page = await GetOrCreatePageAsync(context);
        await page.FillAsync(selector, value, new PageFillOptions { Timeout = 5000 });

        return ToolJson.Serialize(new { action = "fill", selector, status = "filled" });
    }

    private async ValueTask<string> ScreenshotAsync(JsonElement root, ToolExecutionContext context, CancellationToken ct)
    {
        var url = root.GetString("url");
        var page = await GetOrCreatePageAsync(context);

        if (!string.IsNullOrWhiteSpace(url) && Uri.TryCreate(url, UriKind.Absolute, out _))
        {
            await page.GotoAsync(url, new PageGotoOptions { Timeout = 15000, WaitUntil = WaitUntilState.Load });
        }

        var bytes = await page.ScreenshotAsync(new PageScreenshotOptions { FullPage = false });
        var base64 = Convert.ToBase64String(bytes);

        return ToolJson.Serialize(new { screenshot = base64, format = "png", sizeBytes = bytes.Length });
    }

    private async ValueTask<string> ExtractAsync(JsonElement root, ToolExecutionContext context, CancellationToken ct)
    {
        var selector = root.GetString("selector") ?? "body";
        var maxChars = root.GetInt("max_chars") ?? 8000;

        var page = await GetOrCreatePageAsync(context);
        var content = await page.InnerTextAsync(selector);

        if (content.Length > maxChars)
            content = content[..maxChars] + "...(truncated)";

        return ToolJson.Serialize(new { selector, content });
    }

    private async ValueTask<string> CloseAsync(ToolExecutionContext context)
    {
        if (_contexts.TryGetValue(context.Session.Id, out var browserContext))
        {
            await browserContext.CloseAsync();
            _contexts.Remove(context.Session.Id);
            _pages.Remove(context.Session.Id);
        }

        return ToolJson.Serialize(new { status = "closed" });
    }

    private async Task<IPage> GetOrCreatePageAsync(ToolExecutionContext context)
    {
        if (_pages.TryGetValue(context.Session.Id, out var existingPage))
            return existingPage;

        if (_playwright is null)
        {
            _playwright = await Microsoft.Playwright.Playwright.CreateAsync();
        }

        if (_browser is null)
        {
            _browser = await _playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
            {
                Headless = true
            });
        }

        var browserContext = await _browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 720 }
        });

        var page = await browserContext.NewPageAsync();
        _contexts[context.Session.Id] = browserContext;
        _pages[context.Session.Id] = page;

        return page;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var ctx in _contexts.Values)
        {
            try { await ctx.CloseAsync(); } catch { }
        }
        _contexts.Clear();
        _pages.Clear();

        if (_browser is not null)
        {
            try { await _browser.CloseAsync(); } catch { }
        }
        _playwright?.Dispose();
    }
}
