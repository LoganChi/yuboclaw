using System.Text.Json;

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
}
