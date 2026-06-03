using System.Buffers;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Yubo.AI.Claw;

/// <summary>
/// 抓取 URL 内容，返回纯文本（HTML 标签已去除）。
/// 支持重定向跟踪、大小限制、超时控制。
/// </summary>
public sealed partial class WebFetchTool : ITool
{
    private readonly ToolingConfig _config;
    private readonly HttpClient _http;

    public WebFetchTool(ToolingConfig config, HttpClient? httpClient = null)
    {
        _config = config;
        _http = httpClient ?? new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 5
        });
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Yubo.AI.Claw/1.0");
        _http.Timeout = TimeSpan.FromSeconds(_config.WebFetchTimeoutSeconds);
    }

    public string Name => "web_fetch";
    public ToolExposure Exposure => ToolExposure.OnDemand;
    public string Description =>
        "Fetch a web page and return its text content. HTML tags are stripped.";
    public string ParameterSchema =>
        """{"type":"object","properties":{"url":{"type":"string","description":"The URL to fetch"},"max_length":{"type":"integer","description":"Maximum characters to return"}},"required":["url"]}""";

    public async ValueTask<string> ExecuteAsync(string argumentsJson, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(argumentsJson);
        var url = doc.RootElement.GetProperty("url").GetString()!;
        var maxLength = doc.RootElement.TryGetProperty("max_length", out var ml)
            ? ml.GetInt32()
            : _config.WebFetchMaxSizeKb * 1024;
        maxLength = Math.Clamp(maxLength, 100, _config.WebFetchMaxSizeKb * 1024);

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != "http" && uri.Scheme != "https"))
        {
            return "Error: Invalid URL. Only http:// and https:// are supported.";
        }

        try
        {
            using var response = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode)
                return $"Error: HTTP {(int)response.StatusCode} {response.ReasonPhrase}";

            var contentType = response.Content.Headers.ContentType?.MediaType ?? "";
            var maxBytes = _config.WebFetchMaxSizeKb * 1024;

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            var buffer = ArrayPool<byte>.Shared.Rent(16384);
            try
            {
                using var ms = new MemoryStream();
                int bytesRead;
                while (ms.Length < maxBytes &&
                       (bytesRead = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(16384, maxBytes - ms.Length)), ct)) > 0)
                {
                    ms.Write(buffer, 0, bytesRead);
                }

                var raw = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
                var truncated = (int)ms.Length == maxBytes;

                var text = contentType.Contains("html", StringComparison.OrdinalIgnoreCase)
                    ? ExtractTextFromHtml(raw)
                    : raw;

                if (text.Length > maxLength)
                {
                    text = text[..maxLength];
                    truncated = true;
                }

                return $"URL: {uri}\nContent-Type: {contentType}\nLength: {text.Length} chars{(truncated ? " (truncated)" : "")}\n\n{text}";
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
        catch (HttpRequestException ex)
        {
            return $"Error: Request failed — {ex.Message}";
        }
        catch (TaskCanceledException)
        {
            return "Error: Request timed out.";
        }
    }

    public static string ExtractTextFromHtml(string html)
    {
        var cleaned = ScriptStyleRegex().Replace(html, " ");
        cleaned = TagRegex().Replace(cleaned, " ");
        cleaned = cleaned
            .Replace("&amp;", "&").Replace("&lt;", "<").Replace("&gt;", ">")
            .Replace("&quot;", "\"").Replace("&#39;", "'").Replace("&nbsp;", " ");
        cleaned = WhitespaceRegex().Replace(cleaned, " ").Trim();
        return MultiNewlineRegex().Replace(cleaned, "\n\n");
    }

    [GeneratedRegex(@"<(script|style)\b[^>]*>[\s\S]*?</\1>", RegexOptions.IgnoreCase)]
    private static partial Regex ScriptStyleRegex();
    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex TagRegex();
    [GeneratedRegex(@"[ \t]+")]
    private static partial Regex WhitespaceRegex();
    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex MultiNewlineRegex();
}
