namespace Yubo.AI.Claw.Tests;

public class FeishuToolTests
{
    // ── 元数据测试 ──────────────────────────────────────────

    [Fact]
    public void FeishuTool_MetaDataCorrect()
    {
        var config = new FeishuConfig();
        var tool = new FeishuTool(config);

        Assert.Equal("feishu", tool.Name);
        Assert.NotEmpty(tool.Description);
        Assert.Contains("action", tool.ParameterSchema);
        Assert.Contains("search_docs", tool.ParameterSchema);
        Assert.Contains("send_message", tool.ParameterSchema);
    }

    // ── 参数验证测试 ────────────────────────────────────────

    [Fact]
    public async Task FeishuTool_NoCredentials_ReturnsError()
    {
        // 清除环境变量，确保测试不受外部环境干扰
        var origId = Environment.GetEnvironmentVariable("FEISHU_APP_ID");
        var origSecret = Environment.GetEnvironmentVariable("FEISHU_APP_SECRET");
        Environment.SetEnvironmentVariable("FEISHU_APP_ID", null);
        Environment.SetEnvironmentVariable("FEISHU_APP_SECRET", null);
        try
        {
            var config = new FeishuConfig { AppId = "", AppSecret = "" };
            var tool = new FeishuTool(config);

        var args = """{"action":"search_docs","query":"test"}""";
        var result = await tool.ExecuteAsync(args, CancellationToken.None);

        Assert.Contains("credentials", result, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Environment.SetEnvironmentVariable("FEISHU_APP_ID", origId);
            Environment.SetEnvironmentVariable("FEISHU_APP_SECRET", origSecret);
        }
    }

    [Fact]
    public async Task FeishuTool_InvalidAction_ReturnsError()
    {
        var config = new FeishuConfig { AppId = "fake", AppSecret = "fake" };
        var tool = new FeishuTool(config);

        var args = """{"action":"unknown"}""";
        var result = await tool.ExecuteAsync(args, CancellationToken.None);

        Assert.Contains("Unsupported", result);
    }

    [Fact]
    public async Task FeishuTool_SearchDocs_MissingQuery_ReturnsError()
    {
        var config = new FeishuConfig { AppId = "fake", AppSecret = "fake" };
        var tool = new FeishuTool(config);

        var args = """{"action":"search_docs"}""";
        var result = await tool.ExecuteAsync(args, CancellationToken.None);

        Assert.Contains("query", result);
    }

    [Fact]
    public async Task FeishuTool_ReadDoc_MissingDocId_ReturnsError()
    {
        var config = new FeishuConfig { AppId = "fake", AppSecret = "fake" };
        var tool = new FeishuTool(config);

        var args = """{"action":"read_doc"}""";
        var result = await tool.ExecuteAsync(args, CancellationToken.None);

        Assert.Contains("document_id", result);
    }

    [Fact]
    public async Task FeishuTool_SendMessage_MissingParams_ReturnsError()
    {
        var config = new FeishuConfig { AppId = "fake", AppSecret = "fake" };
        var tool = new FeishuTool(config);

        var args = """{"action":"send_message","chat_id":"xxx"}""";
        var result = await tool.ExecuteAsync(args, CancellationToken.None);

        Assert.Contains("text", result);
    }

    // ── 治理测试 ────────────────────────────────────────────

    [Fact]
    public void FeishuTool_Descriptor_SearchDocs_NoApproval()
    {
        var config = new FeishuConfig();
        var tool = new FeishuTool(config);

        var descriptor = tool.ResolveActionDescriptor("""{"action":"search_docs","query":"test"}""");

        Assert.False(descriptor.IsMutation);
        Assert.False(descriptor.RequiresApproval);
    }

    [Fact]
    public void FeishuTool_Descriptor_SendMessage_RequiresApproval()
    {
        var config = new FeishuConfig();
        var tool = new FeishuTool(config);

        var descriptor = tool.ResolveActionDescriptor("""{"action":"send_message","chat_id":"xxx","text":"hi"}""");

        Assert.True(descriptor.IsMutation);
        Assert.True(descriptor.RequiresApproval);
    }

    [Fact]
    public void FeishuTool_Descriptor_ReadDoc_NoApproval()
    {
        var config = new FeishuConfig();
        var tool = new FeishuTool(config);

        var descriptor = tool.ResolveActionDescriptor("""{"action":"read_doc","document_id":"xxx"}""");

        Assert.False(descriptor.IsMutation);
        Assert.False(descriptor.RequiresApproval);
    }

    // ── 真实 API 测试（无凭证跳过）──────────────────────────

    [Fact(Skip = "个人版飞书不支持文档搜索，需要企业版")]
    public async Task FeishuTool_SearchDocs_RealApi()
    {
        var appId = Environment.GetEnvironmentVariable("FEISHU_APP_ID");
        var appSecret = Environment.GetEnvironmentVariable("FEISHU_APP_SECRET");
        if (string.IsNullOrWhiteSpace(appId) || string.IsNullOrWhiteSpace(appSecret))
            return;

        var config = new FeishuConfig { AppId = appId, AppSecret = appSecret };
        var tool = new FeishuTool(config);

        var args = """{"action":"search_docs","query":"test"}""";
        var result = await tool.ExecuteAsync(args, CancellationToken.None);

        Assert.DoesNotContain("Error:", result);
    }

    [Fact]
    public async Task FeishuTool_ReadDoc_RealApi()
    {
        var appId = Environment.GetEnvironmentVariable("FEISHU_APP_ID");
        var appSecret = Environment.GetEnvironmentVariable("FEISHU_APP_SECRET");
        if (string.IsNullOrWhiteSpace(appId) || string.IsNullOrWhiteSpace(appSecret))
            return;

        var config = new FeishuConfig { AppId = appId, AppSecret = appSecret };
        var tool = new FeishuTool(config);

        // 使用一个不存在的 doc_id，应该返回 404 或找不到的错误，但不应该是 credentials 错误
        var args = """{"action":"read_doc","document_id":"test_nonexistent_doc_12345"}""";
        var result = await tool.ExecuteAsync(args, CancellationToken.None);

        // 不应该是凭证错误，应该能走到 API 调用那一步
        Assert.DoesNotContain("credentials", result, StringComparison.OrdinalIgnoreCase);
    }
}
