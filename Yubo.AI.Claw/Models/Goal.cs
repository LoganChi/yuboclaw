using System.Text.Json;

namespace Yubo.AI.Claw;

/// <summary>
/// Goal 模型的运行时表示。一个 Session 同时只有一个活跃 Goal。
/// 持久化通过 GoalStore 序列化为 JSON 存储。
/// </summary>
public sealed class Goal
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string SessionId { get; init; } = "";
    public string Description { get; set; } = "";
    public GoalState State { get; set; } = GoalState.Active;
    public GoalBudget Budget { get; init; } = new();
    public string? Summary { get; set; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// 阻塞检测：记录最近 N 次 Tool 执行失败的签名 (toolName:errorCode)。
    /// 连续 N 次相同签名触发 Blocked。
    /// </summary>
    public List<string> RecentFailureSignatures { get; init; } = [];

    internal string ToJson() => JsonSerializer.Serialize(this, GoalJsonOptions.Instance);

    internal static Goal? FromJson(string json)
    {
        try { return JsonSerializer.Deserialize<Goal>(json, GoalJsonOptions.Instance); }
        catch { return null; }
    }
}

internal sealed class GoalJsonOptions
{
    public static readonly JsonSerializerOptions Instance = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };
}
