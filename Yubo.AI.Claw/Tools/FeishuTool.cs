using System.Text;
using System.Text.Json;

namespace Yubo.AI.Claw;

/// <summary>
/// 飞书集成工具。直接调用飞书 Open API，支持搜索文档、读取文档、发送消息。
/// 内部管理 tenant_access_token 的获取与缓存刷新。
/// </summary>
public sealed class FeishuTool : ITool, IToolActionDescriptorProvider, IDisposable
{
    private readonly FeishuConfig _config;
    private readonly HttpClient _http;

    private string? _cachedToken;
    private DateTime _tokenExpiry = DateTime.MinValue;

    public FeishuTool(FeishuConfig config, HttpClient? httpClient = null)
    {
        _config = config;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(config.TimeoutSeconds) };
    }

    public string Name => "feishu";
    public string Description =>
        "Interact with Feishu (Lark): read documents, send messages. " +
        "search_docs requires enterprise plan. " +
        "Requires FEISHU_APP_ID and FEISHU_APP_SECRET credentials.";
    public string ParameterSchema => """
        {
          "type": "object",
          "properties": {
            "action": { "type": "string", "enum": ["search_docs", "read_doc", "send_message"], "description": "Action to perform" },
            "query": { "type": "string", "description": "Search query (for search_docs)" },
            "document_id": { "type": "string", "description": "Document ID (for read_doc)" },
            "chat_id": { "type": "string", "description": "Chat ID (for send_message)" },
            "text": { "type": "string", "description": "Message text (for send_message)" }
          },
          "required": ["action"]
        }
        """;

    public ToolActionDescriptor ResolveActionDescriptor(string argumentsJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(argumentsJson);
            var action = doc.RootElement.TryGetProperty("action", out var a) ? a.GetString() ?? "" : "";

            return action switch
            {
                "send_message" => new() { IsMutation = true, RequiresApproval = true, Summary = "Send Feishu message" },
                _ => new() { IsMutation = false, RequiresApproval = false, Summary = $"Feishu {action}" }
            };
        }
        catch
        {
            return new() { IsMutation = false, Summary = "Feishu (unknown action)" };
        }
    }

    public async ValueTask<string> ExecuteAsync(string argumentsJson, CancellationToken ct)
    {
        var (appId, appSecret) = ResolveCredentials();
        if (string.IsNullOrWhiteSpace(appId) || string.IsNullOrWhiteSpace(appSecret))
            return "Error: Feishu credentials not configured. Set FeishuConfig.AppId/AppSecret or FEISHU_APP_ID/FEISHU_APP_SECRET env vars.";

        using var args = JsonDocument.Parse(argumentsJson);
        var action = args.RootElement.GetProperty("action").GetString()!;

        return action switch
        {
            "search_docs" => await SearchDocsAsync(args.RootElement, ct),
            "read_doc" => await ReadDocAsync(args.RootElement, ct),
            "send_message" => await SendMessageAsync(args.RootElement, ct),
            _ => $"Error: Unsupported action '{action}'. Supported: search_docs, read_doc, send_message"
        };
    }

    // ── Token 管理 ──────────────────────────────────────────

    private async Task<string> GetTenantTokenAsync(CancellationToken ct)
    {
        if (_cachedToken is not null && DateTime.UtcNow < _tokenExpiry)
            return _cachedToken;

        var (appId, appSecret) = ResolveCredentials();
        var url = $"{_config.BaseUrl}/open-apis/auth/v3/tenant_access_token/internal";

        var body = $"{{\"app_id\":\"{EscapeJson(appId)}\",\"app_secret\":\"{EscapeJson(appSecret)}\"}}";
        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Content = new StringContent(body, Encoding.UTF8, "application/json");

        using var response = await _http.SendAsync(request, ct);
        var responseBody = await response.Content.ReadAsStringAsync(ct);

        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"Auth failed (HTTP {(int)response.StatusCode}): {Truncate(responseBody, 300)}");

        using var doc = JsonDocument.Parse(responseBody);
        var code = doc.RootElement.TryGetProperty("code", out var c) ? c.GetInt32() : -1;
        if (code != 0)
        {
            var msg = doc.RootElement.TryGetProperty("msg", out var m) ? m.GetString() : "unknown";
            throw new HttpRequestException($"Auth failed (code {code}): {msg}");
        }

        _cachedToken = doc.RootElement.GetProperty("tenant_access_token").GetString()!;
        var expire = doc.RootElement.TryGetProperty("expire", out var e) ? e.GetInt32() : 7200;
        _tokenExpiry = DateTime.UtcNow.AddSeconds(expire - 60);

        return _cachedToken;
    }

    // ── Action: search_docs ─────────────────────────────────

    private async Task<string> SearchDocsAsync(JsonElement root, CancellationToken ct)
    {
        if (!root.TryGetProperty("query", out var q) || string.IsNullOrWhiteSpace(q.GetString()))
            return "Error: 'query' is required for search_docs action.";

        var query = q.GetString()!;
        var token = await GetTenantTokenAsync(ct);

        var url = $"{_config.BaseUrl}/open-apis/search/v2/query";
        var body = $"{{\"query\":\"{EscapeJson(query)}\",\"page_size\":10}}";

        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Headers.Add("Authorization", $"Bearer {token}");
        request.Content = new StringContent(body, Encoding.UTF8, "application/json");

        using var response = await _http.SendAsync(request, ct);
        return await FormatResponseAsync(response, "search_docs", ct);
    }

    // ── Action: read_doc ────────────────────────────────────

    private async Task<string> ReadDocAsync(JsonElement root, CancellationToken ct)
    {
        if (!root.TryGetProperty("document_id", out var d) || string.IsNullOrWhiteSpace(d.GetString()))
            return "Error: 'document_id' is required for read_doc action.";

        var documentId = d.GetString()!;
        var token = await GetTenantTokenAsync(ct);

        var url = $"{_config.BaseUrl}/open-apis/docx/v1/documents/{Uri.EscapeDataString(documentId)}/blocks?page_size=500";

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("Authorization", $"Bearer {token}");

        using var response = await _http.SendAsync(request, ct);
        return await FormatResponseAsync(response, "read_doc", ct);
    }

    // ── Action: send_message ────────────────────────────────

    private async Task<string> SendMessageAsync(JsonElement root, CancellationToken ct)
    {
        if (!root.TryGetProperty("chat_id", out var cid) || string.IsNullOrWhiteSpace(cid.GetString()))
            return "Error: 'chat_id' is required for send_message action.";
        if (!root.TryGetProperty("text", out var txt) || string.IsNullOrWhiteSpace(txt.GetString()))
            return "Error: 'text' is required for send_message action.";

        var chatId = cid.GetString()!;
        var text = txt.GetString()!;
        var token = await GetTenantTokenAsync(ct);

        var url = $"{_config.BaseUrl}/open-apis/im/v1/messages?receive_id_type=chat_id";
        var content = $"{{\"text\":\"{EscapeJson(text)}\"}}";
        var body = $"{{\"receive_id\":\"{EscapeJson(chatId)}\",\"msg_type\":\"text\",\"content\":\"{EscapeJson(content)}\"}}";

        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Headers.Add("Authorization", $"Bearer {token}");
        request.Content = new StringContent(body, Encoding.UTF8, "application/json");

        using var response = await _http.SendAsync(request, ct);
        return await FormatResponseAsync(response, "send_message", ct);
    }

    // ── 辅助方法 ────────────────────────────────────────────

    private (string? appId, string? appSecret) ResolveCredentials()
    {
        var appId = !string.IsNullOrWhiteSpace(_config.AppId) ? _config.AppId
            : Environment.GetEnvironmentVariable("FEISHU_APP_ID");
        var appSecret = !string.IsNullOrWhiteSpace(_config.AppSecret) ? _config.AppSecret
            : Environment.GetEnvironmentVariable("FEISHU_APP_SECRET");
        return (appId, appSecret);
    }

    private async Task<string> FormatResponseAsync(HttpResponseMessage response, string action, CancellationToken ct)
    {
        var body = await response.Content.ReadAsStringAsync(ct);

        if (!response.IsSuccessStatusCode)
            return $"Error: Feishu {action} failed (HTTP {(int)response.StatusCode}): {Truncate(body, 500)}";

        // 检查飞书业务错误码
        try
        {
            using var doc = JsonDocument.Parse(body);
            var code = doc.RootElement.TryGetProperty("code", out var c) ? c.GetInt32() : 0;
            if (code != 0)
            {
                var msg = doc.RootElement.TryGetProperty("msg", out var m) ? m.GetString() : "unknown";
                return $"Error: Feishu {action} failed (code {code}): {msg}";
            }
        }
        catch (JsonException)
        {
            // 无法解析 JSON，直接返回原始 body
        }

        return Truncate(body, 8000);
    }

    private static string EscapeJson(string? value)
        => value?.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "\\r") ?? "";

    private static string Truncate(string value, int maxLength)
        => value.Length <= maxLength ? value : value[..maxLength] + "...(truncated)";

    public void Dispose() => _http.Dispose();
}
