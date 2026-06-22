using System.Net;
using System.Text.Json;
using Yubo.AI.Claw;

namespace Yubo.AI.Claw.Tests;

public class SearchAndGitTests
{
    // ── WebSearchTool 测试 ────────────────────────────────

    [Fact]
    public void WebSearchTool_MetaDataCorrect()
    {
        var config = new WebSearchConfig();
        var tool = new WebSearchTool(config);

        Assert.Equal("web_search", tool.Name);
        Assert.NotEmpty(tool.Description);
        Assert.NotEmpty(tool.ParameterSchema);
        Assert.Contains("query", tool.ParameterSchema);
    }

    [Fact]
    public async Task WebSearchTool_UnsupportedProvider_ReturnsError()
    {
        var config = new WebSearchConfig { Provider = "unsupported" };
        var tool = new WebSearchTool(config);

        var args = """{"query":"test"}""";
        var result = await tool.ExecuteAsync(args, CancellationToken.None);

        Assert.Contains("Unsupported", result);
    }

    [Fact]
    public async Task WebSearchTool_NoApiKey_ReturnsError()
    {
        var config = new WebSearchConfig { Provider = "tavily", ApiKey = null };
        var tool = new WebSearchTool(config);

        var args = """{"query":"test"}""";
        var result = await tool.ExecuteAsync(args, CancellationToken.None);

        Assert.Contains("API key", result);
    }

    [Fact]
    public async Task WebSearchTool_FormatResults_NoResults_ReturnsMessage()
    {
        // 直接测试格式化方法
        var emptyResults = """{"results":[]}""";
        using var doc = JsonDocument.Parse(emptyResults);
        var formatted = WebSearchTool.FormatResultsFromElement(doc.RootElement, "results", "title", "url", "content");

        Assert.Contains("No results", formatted);
    }

    [Fact]
    public async Task WebSearchTool_FormatResults_WithResults_ReturnsFormatted()
    {
        var results = """
            {
                "results": [
                    {"title": "Test Title", "url": "https://example.com", "content": "Test snippet"}
                ]
            }
            """;
        using var doc = JsonDocument.Parse(results);
        var formatted = WebSearchTool.FormatResultsFromElement(doc.RootElement, "results", "title", "url", "content");

        Assert.Contains("Test Title", formatted);
        Assert.Contains("https://example.com", formatted);
        Assert.Contains("Test snippet", formatted);
        Assert.Contains("[1]", formatted);
    }

    [Fact]
    public async Task WebSearchTool_Searxng_NoEndpoint_ReturnsError()
    {
        var config = new WebSearchConfig { Provider = "searxng", Endpoint = null };
        var tool = new WebSearchTool(config);

        var args = """{"query":"test"}""";
        var result = await tool.ExecuteAsync(args, CancellationToken.None);

        Assert.Contains("endpoint", result);
    }

    // ── GitTool 测试 ──────────────────────────────────────

    [Fact]
    public void GitTool_MetaDataCorrect()
    {
        var config = new GitToolsConfig();
        var tool = new GitTool(config);

        Assert.Equal("git", tool.Name);
        Assert.NotEmpty(tool.Description);
        Assert.Contains("subcommand", tool.ParameterSchema);
    }

    [Fact]
    public async Task GitTool_UnsupportedSubcommand_ReturnsError()
    {
        var config = new GitToolsConfig();
        var tool = new GitTool(config);

        var args = """{"subcommand":"rebase"}""";
        var result = await tool.ExecuteAsync(args, CancellationToken.None);

        Assert.Contains("Unsupported", result);
    }

    [Fact]
    public async Task GitTool_DestructiveCommandBlocked_WhenNotAllowed()
    {
        var config = new GitToolsConfig { AllowPush = false };
        var tool = new GitTool(config);

        var args = """{"subcommand":"push"}""";
        var result = await tool.ExecuteAsync(args, CancellationToken.None);

        Assert.Contains("disabled", result);
    }

    [Fact]
    public async Task GitTool_ResetHard_BlockedWhenNotAllowed()
    {
        var config = new GitToolsConfig { AllowPush = false };
        var tool = new GitTool(config);

        var args = """{"subcommand":"reset","args":"--hard HEAD~1"}""";
        var result = await tool.ExecuteAsync(args, CancellationToken.None);

        Assert.Contains("disabled", result);
    }

    [Fact]
    public async Task GitTool_Status_ReturnsOutput()
    {
        // 在当前 git 仓库中执行 git status
        var config = new GitToolsConfig();
        var tool = new GitTool(config);

        var args = $$"""{"subcommand":"status","cwd":"D:/Job/self/Yubo.AI.Claw"}""";
        var result = await tool.ExecuteAsync(args, CancellationToken.None);

        // 只要不报错就算通过
        Assert.DoesNotContain("Error", result);
    }

    // ── WebSearchTool 多 key 轮询测试 ─────────────────────

    [Fact]
    public async Task WebSearchTool_MultiKeys_RoundRobin_OnSuccess()
    {
        // 3 个 key，3 次成功调用应该轮流使用 k1/k2/k3
        var handler = new StubHandler(_ => TavilySuccessResponse());
        var tool = new WebSearchTool(new WebSearchConfig
        {
            Provider = "tavily",
            ApiKeys = ["k1", "k2", "k3"]
        }, new HttpClient(handler));

        await tool.ExecuteAsync("""{"query":"q1"}""", CancellationToken.None);
        await tool.ExecuteAsync("""{"query":"q2"}""", CancellationToken.None);
        await tool.ExecuteAsync("""{"query":"q3"}""", CancellationToken.None);

        Assert.Equal(3, handler.Calls.Count);
        Assert.Equal("Bearer k1", handler.Calls[0].Headers.Authorization?.ToString());
        Assert.Equal("Bearer k2", handler.Calls[1].Headers.Authorization?.ToString());
        Assert.Equal("Bearer k3", handler.Calls[2].Headers.Authorization?.ToString());
    }

    [Fact]
    public async Task WebSearchTool_On429_FallsToNextKey()
    {
        // k1 限流，应自动切到 k2
        var handler = new StubHandler(req =>
        {
            var auth = req.Headers.Authorization?.ToString();
            return Task.FromResult(auth == "Bearer k1"
                ? TavilyErrorResponse(429, retryAfterSeconds: 60)
                : TavilySuccessResponse());
        });
        var tool = new WebSearchTool(new WebSearchConfig
        {
            Provider = "tavily",
            ApiKeys = ["k1", "k2"]
        }, new HttpClient(handler));

        var result = await tool.ExecuteAsync("""{"query":"hello"}""", CancellationToken.None);

        Assert.Contains("Test Title", result);          // 成功返回结果
        Assert.Equal(2, handler.Calls.Count);            // 调用了 k1 + k2
        Assert.Equal("Bearer k1", handler.Calls[0].Headers.Authorization?.ToString());
        Assert.Equal("Bearer k2", handler.Calls[1].Headers.Authorization?.ToString());
    }

    [Fact]
    public async Task WebSearchTool_On401_PermanentlySkipsKey()
    {
        var handler = new StubHandler(req =>
        {
            var auth = req.Headers.Authorization?.ToString();
            // k1 永远 401；k2 成功
            return Task.FromResult(auth == "Bearer k1"
                ? TavilyErrorResponse(401)
                : TavilySuccessResponse());
        });
        var tool = new WebSearchTool(new WebSearchConfig
        {
            Provider = "tavily",
            ApiKeys = ["k1", "k2"]
        }, new HttpClient(handler));

        // 第一次调用：k1 401 → 切 k2 成功
        var r1 = await tool.ExecuteAsync("""{"query":"q1"}""", CancellationToken.None);
        Assert.Contains("Test Title", r1);

        // 第二次调用：k1 应被跳过（Invalid），直接用 k2
        handler.Calls.Clear();
        var r2 = await tool.ExecuteAsync("""{"query":"q2"}""", CancellationToken.None);
        Assert.Contains("Test Title", r2);
        Assert.Equal(1, handler.Calls.Count);            // 只调了 k2
        Assert.Equal("Bearer k2", handler.Calls[0].Headers.Authorization?.ToString());
    }

    [Fact]
    public async Task WebSearchTool_AllKeysUnavailable_ReturnsError()
    {
        var handler = new StubHandler(_ => Task.FromResult(TavilyErrorResponse(429, retryAfterSeconds: 60)));
        var tool = new WebSearchTool(new WebSearchConfig
        {
            Provider = "tavily",
            ApiKeys = ["k1", "k2", "k3"]
        }, new HttpClient(handler));

        var result = await tool.ExecuteAsync("""{"query":"q"}""", CancellationToken.None);

        Assert.Contains("All Tavily keys", result);
        // 应该试过全部 3 个 key
        Assert.Equal(3, handler.Calls.Count);
    }

    [Fact]
    public async Task WebSearchTool_RetryAfterHeader_IsRespected()
    {
        var handler = new StubHandler(_ => Task.FromResult(TavilyErrorResponse(429, retryAfterSeconds: 60)));
        var tool = new WebSearchTool(new WebSearchConfig
        {
            Provider = "tavily",
            ApiKeys = ["k1"]
        }, new HttpClient(handler));

        var result = await tool.ExecuteAsync("""{"query":"q"}""", CancellationToken.None);

        Assert.Contains("All Tavily keys", result);
        Assert.Equal(1, handler.Calls.Count);
    }

    [Fact]
    public async Task WebSearchTool_TransientError_DoesNotRotate()
    {
        // 500 错误是 Transient，不应摘除 key，直接返回错误
        var handler = new StubHandler(_ => Task.FromResult(TavilyErrorResponse(500)));
        var tool = new WebSearchTool(new WebSearchConfig
        {
            Provider = "tavily",
            ApiKeys = ["k1", "k2", "k3"]
        }, new HttpClient(handler));

        var result = await tool.ExecuteAsync("""{"query":"q"}""", CancellationToken.None);

        Assert.Contains("Search request failed", result);
        Assert.Contains("HTTP 500", result);
        // Transient 错误只调用一次，直接返回，不轮询
        Assert.Equal(1, handler.Calls.Count);
    }

    private static HttpResponseMessage TavilySuccessResponse()
    {
        var body = """
            {
                "results": [
                    {"title": "Test Title", "url": "https://example.com", "content": "snippet"}
                ]
            }
            """;
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json")
        };
    }

    private static HttpResponseMessage TavilyErrorResponse(int statusCode, int? retryAfterSeconds = null)
    {
        var resp = new HttpResponseMessage((HttpStatusCode)statusCode)
        {
            Content = new StringContent("{\"error\":\"test\"}", System.Text.Encoding.UTF8, "application/json")
        };
        if (retryAfterSeconds.HasValue)
            resp.Headers.Add("Retry-After", retryAfterSeconds.Value.ToString());
        return resp;
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, Task<HttpResponseMessage>> _respond;
        public List<HttpRequestMessage> Calls { get; } = new();

        public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond)
            : this(req => Task.FromResult(respond(req))) { }

        public StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond)
            => _respond = respond;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls.Add(request);
            return _respond(request);
        }
    }
}
