using System.Text.Json;

namespace Yubo.AI.Claw;

/// <summary>
/// 定时任务模型。持久化通过 ScheduledTaskStore 序列化为 JSON 存储。
/// </summary>
public sealed class ScheduledTask
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Prompt { get; set; } = "";
    public ScheduleConfig Schedule { get; set; } = null!;
    public string SessionId { get; init; } = "";
    public string? FeishuDocId { get; set; }
    public bool Enabled { get; set; } = true;
    public string CreatedBy { get; init; } = "";
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastRunAt { get; set; }
    public DateTimeOffset? NextRunAt { get; set; }
    public int RunCount { get; set; }
    public string? LastOutput { get; set; }
    public string? LastError { get; set; }

    internal string ToJson() => JsonSerializer.Serialize(this, SchedulingJsonOptions.Instance);
    internal static ScheduledTask? FromJson(string json)
    {
        try { return JsonSerializer.Deserialize<ScheduledTask>(json, SchedulingJsonOptions.Instance); }
        catch { return null; }
    }
}

internal sealed class SchedulingJsonOptions
{
    public static readonly JsonSerializerOptions Instance = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };
}
