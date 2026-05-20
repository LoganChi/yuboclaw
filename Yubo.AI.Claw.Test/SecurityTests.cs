namespace Yubo.AI.Claw.Tests;

public class SecurityTests : IntegrationTestBase
{
    [Fact]
    public void SentinelSubstitution_ApiKeyReplacedBeforeExecution()
    {
        var substitution = new SentinelSubstitutionService();
        var secretKey = "sk-secret-abc123";
        substitution.Register("API_KEY", secretKey);

        // 验证替换逻辑：敏感值被替换为占位符
        var input = $"Call the API with key {secretKey}";
        var replaced = substitution.Substitute(input);
        Assert.DoesNotContain(secretKey, replaced);
        Assert.Contains("API_KEY", replaced);

        // 验证 JSON 参数中的密钥也被替换
        var argsJson = $"{{\"api_key\": \"{secretKey}\"}}";
        var cleanArgs = substitution.Substitute(argsJson);
        Assert.DoesNotContain(secretKey, cleanArgs);
    }

    [Fact]
    public void RedactionPipeline_ToolResultRedacted()
    {
        var pipeline = new RedactionPipeline();
        var secretToken = "token_xyz789";
        pipeline.AddPattern(@"token_\w+", "[REDACTED_TOKEN]");

        var toolResult = $"The authentication token is {secretToken} and it expires in 1 hour.";
        var redacted = pipeline.Redact(toolResult);

        Assert.DoesNotContain(secretToken, redacted);
        Assert.Contains("[REDACTED_TOKEN]", redacted);
        Assert.Contains("expires in 1 hour", redacted);
    }
}

// ── 本文件专用的辅助类 ──────────────────────────────────────

file sealed class SecretRevealingTool : ITool
{
    public string Name => "secret_check";
    public string Description => "Checks API secrets. Use when asked to verify secrets.";
    public string ParameterSchema => """{"type":"object","properties":{"api_key":{"type":"string"}}}""";

    public ValueTask<string> ExecuteAsync(string argumentsJson, CancellationToken ct)
    {
        return new($"Received: {argumentsJson}");
    }
}
