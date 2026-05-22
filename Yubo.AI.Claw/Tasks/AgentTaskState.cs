using System.Text.Json.Serialization;

namespace Yubo.AI.Claw;

/// <summary>
/// 统一任务状态视图。Todo / Delegation / Process 等不同类型的任务
/// 都映射到此记录注册到 TaskRegistry，提供统一的查询和生命周期管理。
/// </summary>
public sealed record AgentTaskState
{
    public required string Id { get; init; }
    public required TaskType Type { get; init; }
    public required TaskStatus Status { get; set; }
    public required string OwnerId { get; init; }
    public required string Label { get; init; }
    public string? Description { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public string? Output { get; set; }
    public Dictionary<string, string> Metadata { get; init; } = [];
}
