namespace Yubo.AI.Claw;

/// <summary>
/// 图片生成配置（仅支持 SenseNova / 商汤）。
/// </summary>
public sealed class ImageGenConfig
{
    public string? ApiKey { get; init; }
    public string Model { get; init; } = "sensenova-u1-fast";
    public string Size { get; init; } = "2048x2048";
    public int TimeoutSeconds { get; init; } = 120;

    /// <summary>图片下载保存目录。为 null 或空则不下载，只返回 URL。</summary>
    public string? OutputDirectory { get; init; } = "./output";
}
