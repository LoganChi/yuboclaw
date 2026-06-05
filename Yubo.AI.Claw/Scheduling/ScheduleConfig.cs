namespace Yubo.AI.Claw;

/// <summary>
/// 调度配置。不使用 Cron 表达式，用直觉的时间字段表达调度规则。
/// </summary>
public sealed record ScheduleConfig
{
    public required ScheduleType Type { get; init; }

    /// <summary>Interval 模式：间隔分钟数</summary>
    public int? IntervalMinutes { get; init; }

    /// <summary>Daily/Weekly 模式：HH:mm 格式（如 "09:00"）</summary>
    public string? TimeOfDay { get; init; }

    /// <summary>Weekly 模式：星期几</summary>
    public System.DayOfWeek? WeekDay { get; init; }

    /// <summary>根据当前时间（或 after 参数）计算下次执行时间。
    /// Daily/Weekly 使用本地时间比较（用户说"9点"指的是本地9点）。</summary>
    public DateTimeOffset CalculateNextRun(DateTimeOffset? after = null)
    {
        var now = after ?? DateTimeOffset.Now;

        return Type switch
        {
            ScheduleType.Interval => CalculateInterval(now),
            ScheduleType.Daily => CalculateDaily(now),
            ScheduleType.Weekly => CalculateWeekly(now),
            _ => now
        };
    }

    /// <summary>人类可读的调度描述</summary>
    public string ToDescription() => Type switch
    {
        ScheduleType.Interval when IntervalMinutes.HasValue =>
            IntervalMinutes.Value >= 60 && IntervalMinutes.Value % 60 == 0
                ? $"每 {IntervalMinutes.Value / 60} 小时"
                : $"每 {IntervalMinutes.Value} 分钟",
        ScheduleType.Daily when TimeOfDay is not null =>
            $"每天 {TimeOfDay}",
        ScheduleType.Weekly when TimeOfDay is not null && WeekDay.HasValue =>
            $"每{DayOfWeekName(WeekDay.Value)} {TimeOfDay}",
        _ => Type.ToString()
    };

    private DateTimeOffset CalculateInterval(DateTimeOffset now)
    {
        var minutes = Math.Max(IntervalMinutes ?? 1, 1);
        return now.AddMinutes(minutes);
    }

    private DateTimeOffset CalculateDaily(DateTimeOffset now)
    {
        var (hour, minute) = ParseTimeOfDay(TimeOfDay ?? "00:00");
        var todayTarget = new DateTimeOffset(now.Year, now.Month, now.Day, hour, minute, 0, now.Offset);
        return now < todayTarget ? todayTarget : todayTarget.AddDays(1);
    }

    private DateTimeOffset CalculateWeekly(DateTimeOffset now)
    {
        var targetDay = WeekDay ?? System.DayOfWeek.Monday;
        var (hour, minute) = ParseTimeOfDay(TimeOfDay ?? "00:00");

        // 找本周目标日
        var diff = (int)targetDay - (int)now.DayOfWeek;
        if (diff < 0) diff += 7;
        var candidate = new DateTimeOffset(now.Year, now.Month, now.Day, hour, minute, 0, now.Offset)
            .AddDays(diff);

        // 如果已过，推到下周
        if (candidate <= now)
            candidate = candidate.AddDays(7);

        return candidate;
    }

    internal static (int hour, int minute) ParseTimeOfDay(string timeOfDay)
    {
        var parts = timeOfDay.Split(':');
        var hour = parts.Length > 0 && int.TryParse(parts[0], out var h) ? h : 0;
        var minute = parts.Length > 1 && int.TryParse(parts[1], out var m) ? m : 0;
        return (hour, minute);
    }

    private static string DayOfWeekName(System.DayOfWeek day) => day switch
    {
        System.DayOfWeek.Monday => "周一",
        System.DayOfWeek.Tuesday => "周二",
        System.DayOfWeek.Wednesday => "周三",
        System.DayOfWeek.Thursday => "周四",
        System.DayOfWeek.Friday => "周五",
        System.DayOfWeek.Saturday => "周六",
        System.DayOfWeek.Sunday => "周日",
        _ => day.ToString()
    };
}

public enum ScheduleType
{
    Interval,
    Daily,
    Weekly
}
