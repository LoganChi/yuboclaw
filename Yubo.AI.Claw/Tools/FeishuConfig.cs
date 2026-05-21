namespace Yubo.AI.Claw;

/// <summary>
/// 飞书工具配置。
/// AppId / AppSecret 优先从配置读取，回退到环境变量 FEISHU_APP_ID / FEISHU_APP_SECRET。
/// </summary>
public sealed class FeishuConfig
{
    public string? AppId { get; init; }
    public string? AppSecret { get; init; }
    public string BaseUrl { get; init; } = "https://open.feishu.cn";
    public int TimeoutSeconds { get; init; } = 30;
}
