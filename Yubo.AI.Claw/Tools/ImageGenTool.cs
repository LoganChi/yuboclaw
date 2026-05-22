using System.Text;
using System.Text.Json;

namespace Yubo.AI.Claw;

/// <summary>
/// 图片生成工具（仅支持 SenseNova / 商汤）。
/// 使用 OpenAI 兼容接口 POST /v1/images/generations。
/// </summary>
public sealed class ImageGenTool : ITool, IDisposable
{
    private readonly ImageGenConfig _config;
    private readonly HttpClient _http;

    public ImageGenTool(ImageGenConfig config, HttpClient? httpClient = null)
    {
        _config = config;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(config.TimeoutSeconds) };
    }

    public string Name => "image_gen";
    public string Description => "Generate an image from a text prompt using SenseNova. Returns the URL of the generated image.";
    public string ParameterSchema => """
        {
          "type": "object",
          "properties": {
            "prompt": { "type": "string", "description": "Detailed visual description of the image to generate. Describe colors, shapes, composition, layout. Avoid requesting text/numbers/labels in the image." },
            "size": { "type": "string", "description": "Image size: 1024x1024, 1920x1080, 2048x2048", "default": "1920x1080" },
            "negative_prompt": { "type": "string", "description": "What to avoid in the generated image, e.g. 'text, words, blurry, watermark'" }
          },
          "required": ["prompt"]
        }
        """;

    public async ValueTask<string> ExecuteAsync(string argumentsJson, CancellationToken ct)
    {
        var apiKey = ResolveKey();
        if (string.IsNullOrWhiteSpace(apiKey))
            return "Error: API key not configured. Set ImageGenConfig.ApiKey or SENSENOVA_API_KEY env var.";

        using var args = JsonDocument.Parse(argumentsJson);
        var prompt = args.RootElement.GetProperty("prompt").GetString()!;
        var size = args.RootElement.TryGetProperty("size", out var s) ? s.GetString() ?? _config.Size : _config.Size;
        var negativePrompt = args.RootElement.TryGetProperty("negative_prompt", out var np) ? np.GetString() : null;

        var endpoint = "https://token.sensenova.cn/v1/images/generations";

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        request.Headers.Add("Authorization", $"Bearer {apiKey}");

        var bodyJson = BuildRequestBody(prompt, size, negativePrompt);
        request.Content = new StringContent(bodyJson, Encoding.UTF8, "application/json");

        try
        {
            using var response = await _http.SendAsync(request, ct);

            if (!response.IsSuccessStatusCode)
            {
                var errorBody = await response.Content.ReadAsStringAsync(ct);
                return $"Error: Image generation failed (HTTP {(int)response.StatusCode}): {Truncate(errorBody, 500)}";
            }

            using var doc = await JsonDocument.ParseAsync(
                await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);

            if (doc.RootElement.TryGetProperty("data", out var data) && data.GetArrayLength() > 0)
            {
                var first = data[0];
                var imageUrl = first.TryGetProperty("url", out var u) ? u.GetString() : null;

                if (imageUrl is null)
                    return "Image generated but no URL returned.";

                // 下载图片到本地
                var localPath = await DownloadImageAsync(imageUrl, ct);

                var sb = new StringBuilder();
                sb.AppendLine($"Image URL: {imageUrl}");
                if (localPath is not null)
                    sb.AppendLine($"Saved to: {localPath}");

                return sb.ToString().TrimEnd();
            }

            return "Error: Unexpected response format from image API.";
        }
        catch (HttpRequestException ex)
        {
            return $"Error: Image generation request failed — {ex.Message}";
        }
        catch (TaskCanceledException)
        {
            return "Error: Image generation request timed out.";
        }
    }

    private string BuildRequestBody(string prompt, string size, string? negativePrompt)
    {
        var sb = new StringBuilder();
        sb.Append("{\"model\":");
        sb.Append(JsonSerializer.Serialize(_config.Model));
        sb.Append(",\"prompt\":");
        sb.Append(JsonSerializer.Serialize(prompt));
        sb.Append(",\"image_size\":");
        sb.Append(JsonSerializer.Serialize(size));
        if (!string.IsNullOrWhiteSpace(negativePrompt))
        {
            sb.Append(",\"negative_prompt\":");
            sb.Append(JsonSerializer.Serialize(negativePrompt));
        }
        sb.Append(",\"n\":1}");
        return sb.ToString();
    }

    private string? ResolveKey()
    {
        if (!string.IsNullOrWhiteSpace(_config.ApiKey))
            return _config.ApiKey;

        return Environment.GetEnvironmentVariable("SENSENOVA_API_KEY");
    }

    private async Task<string?> DownloadImageAsync(string imageUrl, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_config.OutputDirectory))
            return null;

        try
        {
            var dir = Path.GetFullPath(_config.OutputDirectory);
            if (!Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            var fileName = $"img-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}.png";
            var filePath = Path.Combine(dir, fileName);

            using var response = await _http.GetAsync(imageUrl, ct);
            response.EnsureSuccessStatusCode();

            await using var fs = File.Create(filePath);
            await response.Content.CopyToAsync(fs, ct);

            return filePath;
        }
        catch
        {
            // 下载失败不影响主流程，只是没保存到本地
            return null;
        }
    }

    private static string Truncate(string value, int maxLength)
        => value.Length <= maxLength ? value : value[..maxLength] + "...";

    public void Dispose() => _http.Dispose();
}
