namespace Yubo.AI.Claw;

/// <summary>
/// Google Calendar 工具配置。
/// 支持服务账号凭据（JSON 格式）和环境变量两种方式。
/// </summary>
public sealed class CalendarConfig
{
    /// <summary>
    /// Google Cloud 服务账号 JSON 凭据。
    /// 可通过 GOOGLE_SERVICE_ACCOUNT_JSON 环境变量设置。
    /// </summary>
    public string? ServiceAccountJson { get; init; }

    /// <summary>
    /// 目标日历 ID。默认 "primary"（主日历）。
    /// 可通过 GOOGLE_CALENDAR_ID 环境变量设置。
    /// </summary>
    public string CalendarId { get; init; } = "primary";

    /// <summary>
    /// API 请求超时秒数。
    /// </summary>
    public int TimeoutSeconds { get; init; } = 30;
}
