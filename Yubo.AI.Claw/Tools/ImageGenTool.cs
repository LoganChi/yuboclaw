using System.Text;
using System.Text.Json;

namespace Yubo.AI.Claw;

/// <summary>
/// 图片生成工具（仅支持 SenseNova / 商汤）。
/// 使用 OpenAI 兼容接口 POST /v1/images/generations。
/// 每次生成注册为 Task，可通过 task_list 追踪。
/// 内置并发限制（SemaphoreSlim），避免 API 过载导致超时。
/// </summary>
public sealed class ImageGenTool : IToolWithContext, IDisposable
{
    /// <summary>并发限制：串行请求，避免 SenseNova API 过载和排队超时。</summary>
    private static readonly SemaphoreSlim ConcurrencyLimiter = new(1, 1);

    /// <summary>两次请求之间的冷却时间。SenseNova API 对同一 Key 有速率限制，连续调用会被 hang。</summary>
    private static readonly TimeSpan CooldownBetweenRequests = TimeSpan.FromSeconds(15);

    private readonly ImageGenConfig _config;
    private readonly HttpClient _http;
    private readonly TaskRegistry? _taskRegistry;

    public ImageGenTool(ImageGenConfig config, TaskRegistry? taskRegistry = null, HttpClient? httpClient = null)
    {
        _config = config;
        _taskRegistry = taskRegistry;
        _http = httpClient ?? new HttpClient(new HttpClientHandler
        {
            // 本地代理 (Clash/V2Ray on 127.0.0.1:7897) 会导致 SenseNova API 超时，
            // 必须同时设 UseProxy=false 和 Proxy=null 才能彻底绕过系统代理
            UseProxy = false,
            Proxy = null
        })
        { Timeout = TimeSpan.FromSeconds(config.TimeoutSeconds) };
    }

    public string Name => "image_gen";
    public ToolExposure Exposure => ToolExposure.OnDemand;
    public string Description =>
        "Generate an image from a text prompt using SenseNova U1. " +
        "This is the ONLY way to generate images. Do NOT use shell/curl/python to call image APIs directly. " +
        "Supports readable text rendering when prompt explicitly specifies text content, font style, and visual enhancement. " +
        "Use negative_prompt to exclude unwanted elements. " +
        "Each generation is tracked as a task.";

    public string ParameterSchema => """
        {
          "type": "object",
          "properties": {
            "prompt": { "type": "string", "description": "Detailed visual description. For text: explicitly specify content ('标题文字'行情分析''), font style (bold sans-serif), position (top center), and visual enhancement (white text with dark semi-transparent background). Describe colors, shapes, composition." },
            "size": { "type": "string", "description": "Image size: 1024x1024, 1920x1080, 2048x2048", "default": "1920x1080" },
            "negative_prompt": { "type": "string", "description": "What to avoid: 'blurry, low quality, distorted, watermark, deformed'" }
          },
          "required": ["prompt"]
        }
        """;

    public ValueTask<string> ExecuteAsync(string argumentsJson, CancellationToken ct)
        => ExecuteAsync(argumentsJson, null, ct);

    public async ValueTask<string> ExecuteAsync(string argumentsJson, ToolExecutionContext context, CancellationToken ct)
    {
        var apiKey = ResolveKey();
        if (string.IsNullOrWhiteSpace(apiKey))
            return "Error: API key not configured. Set ImageGenConfig.ApiKey or SENSENOVA_API_KEY env var.";

        using var args = JsonDocument.Parse(argumentsJson);
        var prompt = args.RootElement.GetProperty("prompt").GetString()!;
        var size = args.RootElement.TryGetProperty("size", out var s) ? s.GetString() ?? _config.Size : _config.Size;
        var negativePrompt = args.RootElement.TryGetProperty("negative_prompt", out var np) ? np.GetString() : null;

        // 注册 Task
        var taskId = $"img-{Guid.NewGuid():N}";
        var taskState = _taskRegistry?.Register(new AgentTaskState
        {
            Id = taskId,
            Type = TaskType.Process,
            Status = TaskStatus.Running,
            OwnerId = context?.Session.Id ?? "unknown",
            Label = "图片生成",
            Description = prompt.Length > 80 ? prompt[..80] + "..." : prompt,
            Metadata = new Dictionary<string, string>
            {
                ["prompt"] = prompt,
                ["size"] = size,
            }
        });

        var endpoint = "https://token.sensenova.cn/v1/images/generations";

        // 并发控制：等待可用槽位，避免 SenseNova API 过载
        if (ConcurrencyLimiter.CurrentCount == 0)
            Console.WriteLine("[ImageGenTool] 并发已满，排队等待...");
        await ConcurrencyLimiter.WaitAsync(ct);
        try
        {
            // SenseNova API 对同一 Key 有速率限制，两次请求之间需要冷却
            await Task.Delay(CooldownBetweenRequests, ct);
            return await SendImageRequestAsync(endpoint, apiKey, prompt, size, negativePrompt, taskId, taskState, ct);
        }
        finally
        {
            ConcurrencyLimiter.Release();
        }
    }

    private async ValueTask<string> SendImageRequestAsync(
        string endpoint, string apiKey, string prompt, string size, string? negativePrompt,
        string taskId, AgentTaskState? taskState, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        request.Headers.Add("Authorization", $"Bearer {apiKey}");

        var bodyJson = BuildRequestBody(prompt, size, negativePrompt);
        request.Content = new StringContent(bodyJson, Encoding.UTF8, "application/json");

        var promptPreview = prompt.Length > 80 ? prompt[..80] + "..." : prompt;
        Console.WriteLine($"[ImageGenTool] ┌ 开始生成图片");
        Console.WriteLine($"[ImageGenTool] │ Prompt: {promptPreview}");
        Console.WriteLine($"[ImageGenTool] │ Size: {size}, Negative: {negativePrompt ?? "(none)"}");

        var totalSw = System.Diagnostics.Stopwatch.StartNew();

        try
        {
            // 阶段1：调用 SenseNova API
            var apiSw = System.Diagnostics.Stopwatch.StartNew();
            Console.WriteLine($"[ImageGenTool] │ [1/3] 调用 SenseNova API...");
            using var response = await _http.SendAsync(request, ct);
            var apiMs = apiSw.ElapsedMilliseconds;
            Console.WriteLine($"[ImageGenTool] │ [1/3] API 响应: HTTP {(int)response.StatusCode} ({apiMs}ms)");

            if (!response.IsSuccessStatusCode)
            {
                var errorBody = await response.Content.ReadAsStringAsync(ct);
                var errorMsg = $"Error: Image generation failed (HTTP {(int)response.StatusCode}): {Truncate(errorBody, 500)}";
                _taskRegistry?.UpdateStatus(taskId, TaskStatus.Failed);
                _taskRegistry?.SetOutput(taskId, errorMsg);
                Console.WriteLine($"[ImageGenTool] └ 失败: HTTP {(int)response.StatusCode}");
                return errorMsg;
            }

            // 阶段2：解析响应
            var parseSw = System.Diagnostics.Stopwatch.StartNew();
            using var doc = await JsonDocument.ParseAsync(
                await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);

            if (doc.RootElement.TryGetProperty("data", out var data) && data.GetArrayLength() > 0)
            {
                var first = data[0];
                var imageUrl = first.TryGetProperty("url", out var u) ? u.GetString() : null;

                if (imageUrl is null)
                {
                    _taskRegistry?.UpdateStatus(taskId, TaskStatus.Failed);
                    _taskRegistry?.SetOutput(taskId, "No URL returned");
                    Console.WriteLine($"[ImageGenTool] └ 失败: API 未返回图片 URL");
                    return "Image generated but no URL returned.";
                }

                Console.WriteLine($"[ImageGenTool] │ [2/3] 解析响应成功，获得图片 URL ({parseSw.ElapsedMilliseconds}ms)");

                // 阶段3：下载图片到本地
                var dlSw = System.Diagnostics.Stopwatch.StartNew();
                Console.WriteLine($"[ImageGenTool] │ [3/3] 下载图片到本地...");
                var localPath = await DownloadImageAsync(imageUrl, ct);
                var dlMs = dlSw.ElapsedMilliseconds;

                var sb = new StringBuilder();
                sb.AppendLine($"Image URL: {imageUrl}");
                if (localPath is not null)
                {
                    sb.AppendLine($"Saved to: {localPath}");
                    if (taskState is not null)
                        taskState.Metadata["local_path"] = localPath;
                    Console.WriteLine($"[ImageGenTool] │ [3/3] 下载成功: {localPath} ({dlMs}ms)");
                }
                else
                {
                    sb.AppendLine("Warning: Failed to save image locally. file_path not available for insert_media.");
                    Console.WriteLine($"[ImageGenTool] │ [3/3] 下载失败，仅保留 URL ({dlMs}ms)");
                }

                var result = sb.ToString().TrimEnd();
                _taskRegistry?.UpdateStatus(taskId, TaskStatus.Completed);
                _taskRegistry?.SetOutput(taskId, result);

                var totalMs = totalSw.ElapsedMilliseconds;
                Console.WriteLine($"[ImageGenTool] └ 完成！总计 {totalMs}ms (API={apiMs}ms + 解析={parseSw.ElapsedMilliseconds}ms + 下载={dlMs}ms)");
                return result;
            }

            _taskRegistry?.UpdateStatus(taskId, TaskStatus.Failed);
            _taskRegistry?.SetOutput(taskId, "Unexpected response format");
            Console.WriteLine($"[ImageGenTool] └ 失败: 响应格式异常");
            return "Error: Unexpected response format from image API.";
        }
        catch (HttpRequestException ex)
        {
            var errorMsg = $"Error: Image generation request failed — {ex.Message}";
            _taskRegistry?.UpdateStatus(taskId, TaskStatus.Failed);
            _taskRegistry?.SetOutput(taskId, errorMsg);
            Console.WriteLine($"[ImageGenTool] └ HTTP 异常: {ex.Message} ({totalSw.ElapsedMilliseconds}ms)");
            return errorMsg;
        }
        catch (TaskCanceledException)
        {
            // 超时降级：返回提示而非 Error，让 AI 跳过此图继续流程
            Console.WriteLine("[ImageGenTool] 请求超时，降级跳过");
            return "Image generation timed out. Skip this image and continue with remaining work.";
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
        catch (Exception ex)
        {
            Console.WriteLine($"[ImageGenTool] 图片下载失败: {ex.Message}");
            return null;
        }
    }

    private static string Truncate(string value, int maxLength)
        => value.Length <= maxLength ? value : value[..maxLength] + "...";

    public void Dispose() => _http.Dispose();
}
