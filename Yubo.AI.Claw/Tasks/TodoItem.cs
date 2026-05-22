using System.Text.Json.Serialization;

namespace Yubo.AI.Claw;

/// <summary>
/// Todo 任务项模型。状态直接使用 TaskStatus，与 TaskRegistry 对齐。
/// </summary>
public sealed record TodoItem
{
    public required string Id { get; init; }
    public required string Subject { get; init; }
    public string? Description { get; init; }
    public string? ActiveForm { get; init; }

    [JsonIgnore]
    public string OwnerId { get; init; } = string.Empty;

    public TaskStatus Status { get; init; } = TaskStatus.Pending;

    [JsonIgnore]
    public Dictionary<string, string> Metadata { get; init; } = [];

    [JsonIgnore]
    public List<string> Notes { get; init; } = [];

    public DateTimeOffset CreatedAtUtc { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAtUtc { get; init; } = DateTimeOffset.UtcNow;
}
