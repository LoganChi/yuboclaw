using System.Text;
using System.Text.Json;

namespace Yubo.AI.Claw;

/// <summary>
/// 飞书 Channel：处理 webhook 回调 + 发消息。
/// 内部管理 tenant_access_token 的获取与缓存刷新。
/// </summary>
public sealed class FeishuChannel : IDisposable
{
    private readonly FeishuConfig _config;
    private readonly string _verificationToken;
    private readonly HttpClient _http;

    private string? _cachedToken;
    private DateTime _tokenExpiry = DateTime.MinValue;

    public FeishuChannel(FeishuConfig config, string verificationToken)
    {
        _config = config;
        _verificationToken = verificationToken;
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(config.TimeoutSeconds) };
    }

    // ── Webhook 处理 ──────────────────────────────────────

    public ValueTask<FeishuWebhookResult> HandleWebhookAsync(string body, CancellationToken ct)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;

            // 1. Challenge URL 验证
            if (root.TryGetProperty("challenge", out var challengeProp))
            {
                return new ValueTask<FeishuWebhookResult>(new FeishuWebhookResult
                {
                    Challenge = challengeProp.GetString()
                });
            }

            // 2. 验签：检查 header.token
            if (!string.IsNullOrEmpty(_verificationToken))
            {
                if (root.TryGetProperty("header", out var header) &&
                    header.TryGetProperty("token", out var tokenProp))
                {
                    var token = tokenProp.GetString();
                    if (!string.Equals(token, _verificationToken, StringComparison.Ordinal))
                        return new ValueTask<FeishuWebhookResult>(new FeishuWebhookResult());
                }
            }

            // 3. 仅处理 im.message.receive_v1 事件
            if (!root.TryGetProperty("header", out var eventHeader))
                return new ValueTask<FeishuWebhookResult>(new FeishuWebhookResult());

            var eventType = eventHeader.TryGetProperty("event_type", out var et) ? et.GetString() : "";
            if (!string.Equals(eventType, "im.message.receive_v1", StringComparison.Ordinal))
                return new ValueTask<FeishuWebhookResult>(new FeishuWebhookResult());

            // 4. 解析事件体
            if (!root.TryGetProperty("event", out var eventBody))
                return new ValueTask<FeishuWebhookResult>(new FeishuWebhookResult());

            var sender = eventBody.TryGetProperty("sender", out var s) ? s : default;
            var senderType = sender.TryGetProperty("sender_type", out var st) ? st.GetString() : "";
            var userId = sender.TryGetProperty("sender_id", out var sid)
                ? sid.TryGetProperty("user_id", out var uid) ? uid.GetString() : null
                : null;

            // 5. 过滤 bot 自身消息
            if (string.Equals(senderType, "app", StringComparison.OrdinalIgnoreCase))
                return new ValueTask<FeishuWebhookResult>(new FeishuWebhookResult
                { IsBotEvent = true });

            // 6. 提取消息内容
            var message = eventBody.TryGetProperty("message", out var msg) ? msg : default;
            var chatId = message.TryGetProperty("chat_id", out var cid) ? cid.GetString() : null;
            var msgType = message.TryGetProperty("message_type", out var mt) ? mt.GetString() : "";

            // 仅处理文本消息
            if (!string.Equals(msgType, "text", StringComparison.Ordinal))
                return new ValueTask<FeishuWebhookResult>(new FeishuWebhookResult
                { IsMessageEvent = true, ChatId = chatId });

            var content = message.TryGetProperty("content", out var c) ? c.GetString() ?? "{}" : "{}";
            string? text = null;
            try
            {
                using var contentDoc = JsonDocument.Parse(content);
                text = contentDoc.RootElement.TryGetProperty("text", out var t) ? t.GetString() : null;
            }
            catch { /* ignore parse error */ }

            // 去掉 @机器人 的 at 标签
            if (text is not null)
                text = RemoveAtTag(text);

            return new ValueTask<FeishuWebhookResult>(new FeishuWebhookResult
            {
                IsMessageEvent = true,
                ChatId = chatId,
                UserId = userId,
                Text = text
            });
        }
        catch (JsonException)
        {
            return new ValueTask<FeishuWebhookResult>(new FeishuWebhookResult());
        }
    }

    // ── 发消息 ────────────────────────────────────────────

    public async ValueTask SendAsync(string chatId, string text, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(chatId) || string.IsNullOrWhiteSpace(text))
            return;

        var token = await GetTenantTokenAsync(ct);

        var url = $"{_config.BaseUrl}/open-apis/im/v1/messages?receive_id_type=chat_id";
        var content = $"{{\"text\":\"{EscapeJson(text)}\"}}";
        var body = $"{{\"receive_id\":\"{EscapeJson(chatId)}\",\"msg_type\":\"text\",\"content\":\"{EscapeJson(content)}\"}}";

        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Headers.Add("Authorization", $"Bearer {token}");
        request.Content = new StringContent(body, Encoding.UTF8, "application/json");

        using var response = await _http.SendAsync(request, ct);
        var responseBody = await response.Content.ReadAsStringAsync(ct);

        if (!response.IsSuccessStatusCode)
            Console.WriteLine($"[FeishuChannel] Send failed (HTTP {(int)response.StatusCode}): {Truncate(responseBody, 300)}");
    }

    // ── Token 管理 ────────────────────────────────────────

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
            throw new HttpRequestException($"Feishu auth failed (HTTP {(int)response.StatusCode}): {Truncate(responseBody, 300)}");

        using var doc = JsonDocument.Parse(responseBody);
        var code = doc.RootElement.TryGetProperty("code", out var c) ? c.GetInt32() : -1;
        if (code != 0)
        {
            var msg = doc.RootElement.TryGetProperty("msg", out var m) ? m.GetString() : "unknown";
            throw new HttpRequestException($"Feishu auth failed (code {code}): {msg}");
        }

        _cachedToken = doc.RootElement.GetProperty("tenant_access_token").GetString()!;
        var expire = doc.RootElement.TryGetProperty("expire", out var e) ? e.GetInt32() : 7200;
        _tokenExpiry = DateTime.UtcNow.AddSeconds(expire - 60);

        return _cachedToken;
    }

    private (string? appId, string? appSecret) ResolveCredentials()
    {
        var appId = !string.IsNullOrWhiteSpace(_config.AppId) ? _config.AppId
            : Environment.GetEnvironmentVariable("FEISHU_APP_ID");
        var appSecret = !string.IsNullOrWhiteSpace(_config.AppSecret) ? _config.AppSecret
            : Environment.GetEnvironmentVariable("FEISHU_APP_SECRET");
        return (appId, appSecret);
    }

    // ── 辅助 ──────────────────────────────────────────────

    /// <summary>去掉飞书文本中的 @用户名 标签</summary>
    private static string RemoveAtTag(string text)
    {
        // 飞书 at 格式: @_user_1  或 @All
        var span = text.AsSpan();
        var result = new StringBuilder(text.Length);
        var i = 0;
        while (i < span.Length)
        {
            if (span[i] == '@' && i + 1 < span.Length && span[i + 1] == '_')
            {
                // 跳过 @_user_N 格式
                var j = i + 2;
                while (j < span.Length && span[j] != ' ' && span[j] != '\n')
                    j++;
                i = j;
                // 跳过紧跟的空格
                if (i < span.Length && span[i] == ' ')
                    i++;
            }
            else
            {
                result.Append(span[i]);
                i++;
            }
        }
        return result.ToString().Trim();
    }

    private static string EscapeJson(string? value)
        => value?.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "\\r") ?? "";

    private static string Truncate(string value, int maxLength)
        => value.Length <= maxLength ? value : value[..maxLength] + "...(truncated)";

    public void Dispose() => _http.Dispose();
}

/// <summary>飞书 webhook 解析结果</summary>
public sealed class FeishuWebhookResult
{
    public string? Challenge { get; init; }
    public string? Text { get; init; }
    public string? ChatId { get; init; }
    public string? UserId { get; init; }
    public bool IsBotEvent { get; init; }
    public bool IsMessageEvent { get; init; }
}
