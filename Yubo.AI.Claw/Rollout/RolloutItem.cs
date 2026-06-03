using System.Text.Json.Serialization;

namespace Yubo.AI.Claw;

/// <summary>
/// Rollout 事件类型。使用 JSON 多态序列化，每行一个 JSONL 事件。
/// 参考 Codex 的 RolloutItem 设计。
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(SessionMetaItem), "session_meta")]
[JsonDerivedType(typeof(MessageItem), "message")]
[JsonDerivedType(typeof(ToolCallItem), "tool_call")]
[JsonDerivedType(typeof(ToolResultItem), "tool_result")]
[JsonDerivedType(typeof(CompactedRolloutItem), "compacted")]
[JsonDerivedType(typeof(TurnContextItem), "turn_context")]
public abstract class RolloutItem
{
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>会话元数据（JSONL 文件首行）。</summary>
public sealed class SessionMetaItem : RolloutItem
{
    public string SessionId { get; init; } = "";
    public string ChannelId { get; init; } = "";
    public string SenderId { get; init; } = "";
    public string? ModelId { get; init; }
}

/// <summary>对话消息（用户/AI/系统）。</summary>
public sealed class MessageItem : RolloutItem
{
    public string Role { get; init; } = ""; // "user", "assistant", "system"
    public string Content { get; init; } = "";
}

/// <summary>工具调用。</summary>
public sealed class ToolCallItem : RolloutItem
{
    public string ToolName { get; init; } = "";
    public string Arguments { get; init; } = "{}";
    public string? CallId { get; init; }
}

/// <summary>工具执行结果。</summary>
public sealed class ToolResultItem : RolloutItem
{
    public string? CallId { get; init; }
    public string ToolName { get; init; } = "";
    public string Result { get; init; } = "";
    public bool Failed { get; init; }
}

/// <summary>
/// 上下文压缩事件。包含摘要文本和压缩前的完整历史快照（replacement_history），
/// 用于 Rollout Reconstruction 时精确重建。
/// </summary>
public sealed class CompactedRolloutItem : RolloutItem
{
    /// <summary>压缩摘要。</summary>
    public string Summary { get; init; } = "";

    /// <summary>压缩后的替换历史（用于 Resume 重建的基础）。</summary>
    public List<MessageItem>? ReplacementHistory { get; init; }

    /// <summary>压缩前的 token 数。</summary>
    public int TokensBefore { get; init; }

    /// <summary>压缩触发类型。</summary>
    public string? Trigger { get; init; }
}

/// <summary>Turn 上下文快照（模型名、Turn号等元数据）。</summary>
public sealed class TurnContextItem : RolloutItem
{
    public string? ModelId { get; init; }
    public int TurnNumber { get; init; }
    public string? GoalId { get; init; }
    public int TotalInputTokens { get; init; }
    public int TotalOutputTokens { get; init; }
    public int ContextTokens { get; init; }
    public TurnContextPlanSnapshot? Plan { get; init; }
}
