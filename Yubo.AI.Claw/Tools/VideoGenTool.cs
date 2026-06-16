using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Yubo.AI.Claw;

/// <summary>
/// 视频生成工具（Agnes-Video-V2.0）。
/// 使用异步任务模型：POST /v1/videos 创建任务 → 轮询 GET /agnesapi?video_id=xxx。
///
/// 行为策略（方案 C：混合模式）：
///   1. 创建任务后，同步轮询最多 SyncWaitSeconds（默认 90s）。
///   2. 在等待窗口内完成 → 返回视频 URL + 本地路径。
///   3. 超时仍未完成 → 返回 task_id/video_id，AI 可用 task_output 后续查询。
///
/// 支持四种模式：
///   - text2video：纯文本生成
///   - image2video：单图动画（传 image URL）
///   - multi-image：多图引导（传 images 数组）
///   - keyframes：关键帧过渡（传 images + mode=keyframes）
/// </summary>
public sealed class VideoGenTool : IToolWithContext, IDisposable
{
    private readonly VideoGenConfig _config;
    private readonly HttpClient _http;
    private readonly TaskRegistry? _taskRegistry;

    public VideoGenTool(VideoGenConfig config, TaskRegistry? taskRegistry = null, HttpClient? httpClient = null)
    {
        _config = config;
        _taskRegistry = taskRegistry;
        _http = httpClient ?? new HttpClient(new HttpClientHandler
        {
            // 与 ImageGenTool 保持一致：绕过本地代理避免超时
            UseProxy = false,
            Proxy = null
        })
        { Timeout = TimeSpan.FromSeconds(config.RequestTimeoutSeconds) };
    }

    public string Name => "video_gen";
    public ToolExposure Exposure => ToolExposure.OnDemand;
    public string Description =>
        "Generate a video from a text prompt or image(s) using Agnes-Video-V2.0. " +
        "This is the ONLY way to generate videos. Do NOT use shell/curl/python to call video APIs directly. " +
        "Modes: text2video (default), image2video (animate one image), multi-image (multiple reference images), " +
        "keyframes (smooth transition between keyframe images). " +
        "Video generation is asynchronous: usually completes in 60-180 seconds. " +
        "If not done within the sync wait window, returns task_id for later polling via task_output.";

    public string ParameterSchema => """
        {
          "type": "object",
          "properties": {
            "prompt": { "type": "string", "description": "Detailed description: [Subject] + [Action] + [Scene] + [Camera] + [Lighting] + [Style]. E.g. 'A cat walking on the beach at sunset, cinematic tracking shot, warm golden lighting'." },
            "mode": { "type": "string", "enum": ["text2video", "image2video", "multi-image", "keyframes"], "default": "text2video" },
            "image": { "type": "string", "description": "Single image URL for image2video mode." },
            "images": { "type": "array", "items": { "type": "string" }, "description": "Multiple image URLs for multi-image or keyframes mode." },
            "negative_prompt": { "type": "string", "description": "What to avoid: 'blurry, low quality, distorted, watermark'." },
            "seed": { "type": "integer", "description": "Random seed for reproducible results." }
          },
          "required": ["prompt"]
        }
        """;

    public ValueTask<string> ExecuteAsync(string argumentsJson, CancellationToken ct)
        => ExecuteAsync(argumentsJson, null, ct);

    public async ValueTask<string> ExecuteAsync(string argumentsJson, ToolExecutionContext? context, CancellationToken ct)
    {
        var apiKey = ResolveKey();
        if (string.IsNullOrWhiteSpace(apiKey))
            return "Error: API key not configured. Set VideoGen:ApiKey in appsettings.json or AGNES_API_KEY env var.";

        using var args = JsonDocument.Parse(argumentsJson);
        var prompt = args.RootElement.GetProperty("prompt").GetString()!;
        var mode = args.RootElement.TryGetProperty("mode", out var m) ? m.GetString() ?? "text2video" : "text2video";
        var image = args.RootElement.TryGetProperty("image", out var img) ? img.GetString() : null;
        var images = args.RootElement.TryGetProperty("images", out var imgs) && imgs.ValueKind == JsonValueKind.Array
            ? imgs.EnumerateArray().Select(x => x.GetString()!).Where(s => !string.IsNullOrEmpty(s)).ToArray()
            : null;
        var negativePrompt = args.RootElement.TryGetProperty("negative_prompt", out var np) ? np.GetString() : null;
        var seed = args.RootElement.TryGetProperty("seed", out var sd) && sd.TryGetInt64(out var seedVal)
            ? (int?)seedVal : null;

        // 注册 Task
        var taskId = $"vid-{Guid.NewGuid():N}";
        var promptPreview = prompt.Length > 80 ? prompt[..80] + "..." : prompt;
        var taskState = _taskRegistry?.Register(new AgentTaskState
        {
            Id = taskId,
            Type = TaskType.Process,
            Status = TaskStatus.Running,
            OwnerId = context?.Session.Id ?? "unknown",
            Label = "视频生成",
            Description = $"[{mode}] {promptPreview}",
            Metadata = new Dictionary<string, string>
            {
                ["prompt"] = prompt,
                ["mode"] = mode,
            }
        });

        var totalSw = Stopwatch.StartNew();
        Console.WriteLine($"[VideoGenTool] ┌ 开始生成视频 [{mode}]");
        Console.WriteLine($"[VideoGenTool] │ Prompt: {promptPreview}");

        try
        {
            // 阶段 1：创建任务
            var createSw = Stopwatch.StartNew();
            Console.WriteLine($"[VideoGenTool] │ [1/3] 创建 Agnes 视频任务...");
            var (videoId, agnesTaskId) = await CreateTaskAsync(apiKey, prompt, mode, image, images, negativePrompt, seed, ct);
            Console.WriteLine($"[VideoGenTool] │ [1/3] 任务已创建 ({createSw.ElapsedMilliseconds}ms)");
            Console.WriteLine($"[VideoGenTool] │   video_id: {videoId[..Math.Min(40, videoId.Length)]}...");
            Console.WriteLine($"[VideoGenTool] │   task_id:  {agnesTaskId}");

            if (taskState is not null)
            {
                taskState.Metadata["video_id"] = videoId;
                taskState.Metadata["agnes_task_id"] = agnesTaskId;
            }

            // 阶段 2：同步轮询（方案 C 核心：限时窗口）
            var syncDeadline = TimeSpan.FromSeconds(_config.SyncWaitSeconds);
            var pollInterval = TimeSpan.FromSeconds(_config.PollIntervalSeconds);
            Console.WriteLine($"[VideoGenTool] │ [2/3] 同步等待最多 {_config.SyncWaitSeconds}s...");

            using var syncCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            syncCts.CancelAfter(syncDeadline);

            try
            {
                var result = await PollUntilCompleteAsync(apiKey, videoId, pollInterval, syncCts.Token);
                Console.WriteLine($"[VideoGenTool] │ [2/3] 同步窗口内完成 ({totalSw.ElapsedMilliseconds}ms)");

                // 阶段 3：下载视频
                var videoUrl = result.GetProperty("remixed_from_video_id").GetString()!;
                Console.WriteLine($"[VideoGenTool] │ [3/3] 下载视频...");
                var localPath = await DownloadVideoAsync(videoUrl, ct);

                var sb = new StringBuilder();
                sb.AppendLine($"Video URL: {videoUrl}");
                var duration = result.TryGetProperty("seconds", out var s) ? s.GetString() : "?";
                var sizeStr = result.TryGetProperty("size", out var sz) ? sz.GetString() : "?";
                sb.AppendLine($"Duration: {duration}s");
                sb.AppendLine($"Size: {sizeStr}");
                if (localPath is not null)
                {
                    sb.AppendLine($"Saved to: {localPath}");
                    if (taskState is not null)
                        taskState.Metadata["local_path"] = localPath;
                }

                var finalResult = sb.ToString().TrimEnd();
                _taskRegistry?.UpdateStatus(taskId, TaskStatus.Completed);
                _taskRegistry?.SetOutput(taskId, finalResult);
                Console.WriteLine($"[VideoGenTool] └ 完成！总计 {totalSw.ElapsedMilliseconds}ms");
                return finalResult;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // 同步窗口超时（非外部取消）→ 降级返回 task_id
                Console.WriteLine($"[VideoGenTool] │ [2/3] 同步窗口超时，降级返回 task_id");

                var sb = new StringBuilder();
                sb.AppendLine($"Video generation is still in progress (started {totalSw.Elapsed.TotalSeconds:F0}s ago).");
                sb.AppendLine($"It typically takes 60-180 seconds total.");
                sb.AppendLine();
                sb.AppendLine($"To check the result later:");
                sb.AppendLine($"  - Internal task_id: {taskId}");
                sb.AppendLine($"  - Agnes video_id:   {videoId}");
                sb.AppendLine();
                sb.AppendLine("Use the task_output tool with the internal task_id above to poll the final result.");

                var pendingResult = sb.ToString().TrimEnd();
                // 保持 Running 状态，后续轮询可更新
                _taskRegistry?.SetOutput(taskId, pendingResult);
                Console.WriteLine($"[VideoGenTool] └ 降级返回 (task_id={taskId})");
                return pendingResult;
            }
        }
        catch (HttpRequestException ex)
        {
            var errorMsg = $"Error: Video generation request failed — {ex.Message}";
            _taskRegistry?.UpdateStatus(taskId, TaskStatus.Failed);
            _taskRegistry?.SetOutput(taskId, errorMsg);
            Console.WriteLine($"[VideoGenTool] └ HTTP 异常: {ex.Message} ({totalSw.ElapsedMilliseconds}ms)");
            return errorMsg;
        }
        catch (TaskCanceledException)
        {
            Console.WriteLine("[VideoGenTool] 外部请求被取消");
            _taskRegistry?.UpdateStatus(taskId, TaskStatus.Killed);
            throw;
        }
    }

    /// <summary>创建 Agnes 视频任务，返回 (video_id, task_id)。</summary>
    private async Task<(string videoId, string taskId)> CreateTaskAsync(
        string apiKey, string prompt, string mode,
        string? image, string[]? images, string? negativePrompt, int? seed,
        CancellationToken ct)
    {
        var url = $"{_config.BaseUrl}/v1/videos";
        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Headers.Add("Authorization", $"Bearer {apiKey}");

        var body = BuildCreateBody(prompt, mode, image, images, negativePrompt, seed);
        request.Content = new StringContent(body, Encoding.UTF8, "application/json");

        using var response = await _http.SendAsync(request, ct);
        var responseBody = await response.Content.ReadAsStringAsync(ct);

        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(
                $"Agnes API returned HTTP {(int)response.StatusCode}: {Truncate(responseBody, 500)}");

        using var doc = JsonDocument.Parse(responseBody);
        var root = doc.RootElement;
        var videoId = root.GetProperty("video_id").GetString()
            ?? throw new InvalidOperationException("Agnes API did not return video_id");
        var taskId = root.TryGetProperty("task_id", out var t) ? t.GetString() ?? videoId : videoId;
        return (videoId, taskId);
    }

    /// <summary>手动拼接请求 JSON。比 Utf8JsonWriter 直观，且能直接拿字符串结果。</summary>
    private string BuildCreateBody(string prompt, string mode, string? image, string[]? images,
        string? negativePrompt, int? seed)
    {
        var sb = new StringBuilder();
        sb.Append('{');
        sb.Append("\"model\":").Append(JsonSerializer.Serialize(_config.Model));
        sb.Append(",\"prompt\":").Append(JsonSerializer.Serialize(prompt));
        sb.Append(",\"width\":").Append(_config.Width);
        sb.Append(",\"height\":").Append(_config.Height);
        sb.Append(",\"num_frames\":").Append(_config.NumFrames);
        sb.Append(",\"frame_rate\":").Append(_config.FrameRate);

        if (!string.IsNullOrWhiteSpace(negativePrompt))
            sb.Append(",\"negative_prompt\":").Append(JsonSerializer.Serialize(negativePrompt));
        if (seed.HasValue)
            sb.Append(",\"seed\":").Append(seed.Value);

        switch (mode)
        {
            case "image2video" when !string.IsNullOrEmpty(image):
                sb.Append(",\"image\":").Append(JsonSerializer.Serialize(image));
                break;
            case "multi-image" when images is { Length: > 0 }:
                sb.Append(",\"extra_body\":{\"image\":")
                  .Append(JsonSerializer.Serialize(images))
                  .Append('}');
                break;
            case "keyframes" when images is { Length: > 0 }:
                sb.Append(",\"extra_body\":{\"image\":")
                  .Append(JsonSerializer.Serialize(images))
                  .Append(",\"mode\":\"keyframes\"}");
                break;
        }

        sb.Append('}');
        return sb.ToString();
    }

    /// <summary>轮询直到完成或取消。</summary>
    private async Task<JsonElement> PollUntilCompleteAsync(
        string apiKey, string videoId, TimeSpan interval, CancellationToken ct)
    {
        var url = $"{_config.BaseUrl}/agnesapi?video_id={Uri.EscapeDataString(videoId)}&model_name={Uri.EscapeDataString(_config.Model)}";

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Add("Authorization", $"Bearer {apiKey}");
            using var response = await _http.SendAsync(request, ct);
            var body = await response.Content.ReadAsStringAsync(ct);

            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException(
                    $"Poll failed HTTP {(int)response.StatusCode}: {Truncate(body, 300)}");

            using var doc = JsonDocument.Parse(body);
            var status = doc.RootElement.GetProperty("status").GetString() ?? "unknown";
            var progress = doc.RootElement.TryGetProperty("progress", out var p) ? p.GetInt32() : 0;
            Console.WriteLine($"[VideoGenTool] │        status={status}, progress={progress}%");

            if (status == "completed")
                return doc.RootElement.Clone();

            if (status == "failed")
            {
                var err = doc.RootElement.TryGetProperty("error", out var e) ? e.ToString() : "unknown";
                throw new HttpRequestException($"Agnes video generation failed: {Truncate(err, 300)}");
            }

            await Task.Delay(interval, ct);
        }
    }

    private async Task<string?> DownloadVideoAsync(string videoUrl, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_config.OutputDirectory))
            return null;

        try
        {
            var dir = Path.GetFullPath(_config.OutputDirectory);
            if (!Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            var fileName = $"vid-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}.mp4";
            var filePath = Path.Combine(dir, fileName);

            using var response = await _http.GetAsync(videoUrl, ct);
            response.EnsureSuccessStatusCode();

            await using var fs = File.Create(filePath);
            await response.Content.CopyToAsync(fs, ct);

            return filePath;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[VideoGenTool] 视频下载失败: {ex.Message}");
            return null;
        }
    }

    private string? ResolveKey()
    {
        if (!string.IsNullOrWhiteSpace(_config.ApiKey))
            return _config.ApiKey;
        return Environment.GetEnvironmentVariable("AGNES_API_KEY");
    }

    private static string Truncate(string value, int maxLength)
        => value.Length <= maxLength ? value : value[..maxLength] + "...";

    public void Dispose() => _http.Dispose();
}
