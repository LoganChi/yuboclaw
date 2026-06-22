using System.Net;
using System.Text;
using System.Text.Json;

namespace Yubo.AI.Claw;

/// <summary>
/// Web 搜索工具。支持 Tavily / Brave / SearXNG 后端。
/// Tavily 与 Brave 支持多 key 轮询：429 自动冷却、401/403 永久摘除、402 月度配额隔离。
/// 返回格式化的搜索结果：标题、URL、摘要。
/// </summary>
public sealed class WebSearchTool : ITool
{
    private readonly WebSearchConfig _config;
    private readonly HttpClient _http;
    private readonly SearchKeyRotator _rotator;

    public WebSearchTool(WebSearchConfig config, HttpClient? httpClient = null)
    {
        _config = config;
        _http = httpClient ?? new HttpClient();
        _rotator = new SearchKeyRotator(config.KeyCooldownSeconds);
    }

    public string Name => "web_search";
    public string Description => "Search the web for current information. Returns titles, URLs, and snippets.";
    public string ParameterSchema => """
        {
          "type": "object",
          "properties": {
            "query": { "type": "string", "description": "Search query" },
            "max_results": { "type": "integer", "default": 5, "description": "Maximum results to return" }
          },
          "required": ["query"]
        }
        """;

    public async ValueTask<string> ExecuteAsync(string argumentsJson, CancellationToken ct)
    {
        using var args = JsonDocument.Parse(argumentsJson);
        var query = args.RootElement.GetProperty("query").GetString()!;
        var maxResults = args.RootElement.TryGetProperty("max_results", out var mr)
            ? mr.GetInt32()
            : _config.MaxResults;

        maxResults = Math.Clamp(maxResults, 1, 20);

        try
        {
            return _config.Provider.ToLowerInvariant() switch
            {
                "tavily" => await SearchTavilyAsync(query, maxResults, ct),
                "brave" => await SearchBraveAsync(query, maxResults, ct),
                "searxng" => await SearchSearxngAsync(query, maxResults, ct),
                _ => $"Error: Unsupported search provider '{_config.Provider}'. Use tavily, brave, or searxng."
            };
        }
        catch (HttpRequestException ex)
        {
            return $"Error: Search request failed — {ex.Message}";
        }
        catch (TaskCanceledException)
        {
            return "Error: Search request timed out.";
        }
    }

    private async Task<string> SearchTavilyAsync(string query, int maxResults, CancellationToken ct)
    {
        var keys = _config.EffectiveApiKeys();
        if (keys.Count == 0)
            return "Error: API key not configured. Set WebSearchConfig.ApiKeys.";

        for (int attempt = 0; attempt < keys.Count; attempt++)
        {
            var acquired = _rotator.TryAcquire(keys, out var state);
            if (acquired is null)
                return $"Error: All Tavily keys unavailable (last state: {state}).";

            var (success, body, error) = await SendTavilyOnceAsync(acquired, query, maxResults, ct);

            if (success)
            {
                _rotator.ReportSuccess(acquired);
                return body;
            }

            switch (error.Kind)
            {
                case SearchErrorKind.RateLimited:
                    _rotator.ReportRateLimited(acquired, error.RetryAfter);
                    continue;
                case SearchErrorKind.Invalid:
                    _rotator.ReportInvalid(acquired);
                    continue;
                case SearchErrorKind.QuotaExhausted:
                    _rotator.ReportQuotaExhausted(acquired);
                    continue;
                case SearchErrorKind.Transient:
                default:
                    // 网络 / 5xx：不摘除 key，直接返回。上层若需要可重试。
                    return $"Error: Search request failed — {error.Message}";
            }
        }

        return "Error: All Tavily keys exhausted in this attempt.";
    }

    private async Task<(bool success, string body, SearchError error)> SendTavilyOnceAsync(
        string apiKey, string query, int maxResults, CancellationToken ct)
    {
        var url = "https://api.tavily.com/search";
        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Headers.Add("Authorization", $"Bearer {apiKey}");

        var bodyJson = $"{{\"query\":{JsonSerializer.Serialize(query)},\"max_results\":{maxResults},\"include_answer\":false}}";
        request.Content = new StringContent(bodyJson, Encoding.UTF8, "application/json");

        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
        {
            var kind = ClassifyStatus(response.StatusCode);
            var retryAfter = TryParseRetryAfter(response);
            var msg = $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}";
            return (false, "", new SearchError(kind, msg, retryAfter));
        }

        using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        var formatted = FormatResultsFromElement(doc.RootElement, "results", "title", "url", "content");
        return (true, formatted, SearchError.None);
    }

    private async Task<string> SearchBraveAsync(string query, int maxResults, CancellationToken ct)
    {
        var keys = _config.EffectiveApiKeys();
        if (keys.Count == 0)
            return "Error: API key not configured. Set WebSearchConfig.ApiKeys.";

        for (int attempt = 0; attempt < keys.Count; attempt++)
        {
            var acquired = _rotator.TryAcquire(keys, out var state);
            if (acquired is null)
                return $"Error: All Brave keys unavailable (last state: {state}).";

            var (success, body, error) = await SendBraveOnceAsync(acquired, query, maxResults, ct);

            if (success)
            {
                _rotator.ReportSuccess(acquired);
                return body;
            }

            switch (error.Kind)
            {
                case SearchErrorKind.RateLimited:
                    _rotator.ReportRateLimited(acquired, error.RetryAfter);
                    continue;
                case SearchErrorKind.Invalid:
                    _rotator.ReportInvalid(acquired);
                    continue;
                case SearchErrorKind.QuotaExhausted:
                    _rotator.ReportQuotaExhausted(acquired);
                    continue;
                case SearchErrorKind.Transient:
                default:
                    return $"Error: Search request failed — {error.Message}";
            }
        }

        return "Error: All Brave keys exhausted in this attempt.";
    }

    private async Task<(bool success, string body, SearchError error)> SendBraveOnceAsync(
        string apiKey, string query, int maxResults, CancellationToken ct)
    {
        var url = $"https://api.search.brave.com/res/v1/web/search?q={Uri.EscapeDataString(query)}&count={maxResults}";
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("Accept", "application/json");
        request.Headers.Add("X-Subscription-Token", apiKey);

        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
        {
            var kind = ClassifyStatus(response.StatusCode);
            var retryAfter = TryParseRetryAfter(response);
            var msg = $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}";
            return (false, "", new SearchError(kind, msg, retryAfter));
        }

        using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);

        if (doc.RootElement.TryGetProperty("web", out var web)
            && web.TryGetProperty("results", out var results))
        {
            return (true, FormatResultsFromArray(results, "title", "url", "description"), SearchError.None);
        }

        return (true, "No results found.", SearchError.None);
    }

    private async Task<string> SearchSearxngAsync(string query, int maxResults, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_config.Endpoint))
            return "Error: SearXNG endpoint not configured. Set WebSearchConfig.Endpoint.";

        var endpoint = _config.Endpoint.TrimEnd('/');
        var url = $"{endpoint}/search?q={Uri.EscapeDataString(query)}&format=json&pageno=1";

        using var response = await _http.GetAsync(url, ct);
        response.EnsureSuccessStatusCode();

        using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        return FormatResultsFromElement(doc.RootElement, "results", "title", "url", "content", maxResults);
    }

    private static SearchErrorKind ClassifyStatus(HttpStatusCode statusCode)
    {
        return (int)statusCode switch
        {
            401 or 403 => SearchErrorKind.Invalid,
            429 => SearchErrorKind.RateLimited,
            402 => SearchErrorKind.QuotaExhausted,
            _ => SearchErrorKind.Transient,
        };
    }

    private static TimeSpan? TryParseRetryAfter(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("Retry-After", out var values))
            return null;

        var raw = values.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(raw)) return null;

        // 两种格式：delta-seconds 或 HTTP-date
        if (int.TryParse(raw, out var seconds) && seconds > 0)
            return TimeSpan.FromSeconds(seconds);

        if (DateTimeOffset.TryParse(raw, out var date))
        {
            var delta = date - DateTimeOffset.UtcNow;
            return delta > TimeSpan.Zero ? delta : null;
        }

        return null;
    }

    /// <summary>
    /// 从 JSON 元素格式化搜索结果。公开以便测试。
    /// </summary>
    public static string FormatResultsFromElement(
        JsonElement root,
        string arrayProp,
        string titleProp,
        string urlProp,
        string snippetProp,
        int? limit = null)
    {
        if (!root.TryGetProperty(arrayProp, out var results) || results.GetArrayLength() == 0)
            return "No results found.";

        return FormatResultsFromArray(results, titleProp, urlProp, snippetProp, limit);
    }

    private static string FormatResultsFromArray(
        JsonElement results,
        string titleProp,
        string urlProp,
        string snippetProp,
        int? limit = null)
    {
        var sb = new StringBuilder();
        var count = 0;

        foreach (var item in results.EnumerateArray())
        {
            if (limit.HasValue && count >= limit.Value) break;

            var title = item.TryGetProperty(titleProp, out var t) ? t.GetString() : "(no title)";
            var url = item.TryGetProperty(urlProp, out var u) ? u.GetString() : "";
            var snippet = item.TryGetProperty(snippetProp, out var s) ? s.GetString() : "";

            count++;
            sb.AppendLine($"[{count}] {title}");
            if (!string.IsNullOrEmpty(url))
                sb.AppendLine($"    {url}");
            if (!string.IsNullOrEmpty(snippet))
                sb.AppendLine($"    {snippet}");
            sb.AppendLine();
        }

        return count > 0 ? sb.ToString() : "No results found.";
    }
}

internal enum SearchErrorKind
{
    Transient,
    RateLimited,
    Invalid,
    QuotaExhausted,
}

internal sealed class SearchError
{
    public static readonly SearchError None = new(SearchErrorKind.Transient, "", null);

    public SearchErrorKind Kind { get; }
    public string Message { get; }
    public TimeSpan? RetryAfter { get; }

    public SearchError(SearchErrorKind kind, string message, TimeSpan? retryAfter)
    {
        Kind = kind;
        Message = message;
        RetryAfter = retryAfter;
    }
}
