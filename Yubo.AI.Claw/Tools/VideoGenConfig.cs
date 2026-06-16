namespace Yubo.AI.Claw;

/// <summary>
/// 视频生成配置（Agnes-Video-V2.0）。
/// API 文档: https://agnes-ai.com/doc/agnes-video-v20
/// 异步任务模型：POST /v1/videos 创建 → GET /agnesapi?video_id=xxx 轮询。
/// </summary>
public sealed class VideoGenConfig
{
    public string? ApiKey { get; init; }
    public string Model { get; init; } = "agnes-video-v2.0";
    public string BaseUrl { get; init; } = "https://apihub.agnes-ai.com";

    /// <summary>视频宽度。默认 1152。</summary>
    public int Width { get; init; } = 1152;

    /// <summary>视频高度。默认 768。</summary>
    public int Height { get; init; } = 768;

    /// <summary>总帧数，必须 ≤ 441 且满足 8n+1（如 81/121/161/241/441）。默认 121 ≈ 5s @ 24fps。</summary>
    public int NumFrames { get; init; } = 121;

    /// <summary>帧率，1-60。默认 24。</summary>
    public int FrameRate { get; init; } = 24;

    /// <summary>单次请求超时（秒）。默认 30。</summary>
    public int RequestTimeoutSeconds { get; init; } = 30;

    /// <summary>同步等待阶段的最长时间（秒）。超时后返回 task_id 降级。默认 90。</summary>
    public int SyncWaitSeconds { get; init; } = 90;

    /// <summary>轮询间隔（秒）。默认 8。</summary>
    public int PollIntervalSeconds { get; init; } = 8;

    /// <summary>视频下载保存目录。null/空 则只返回 URL。</summary>
    public string? OutputDirectory { get; init; } = "./output";
}
