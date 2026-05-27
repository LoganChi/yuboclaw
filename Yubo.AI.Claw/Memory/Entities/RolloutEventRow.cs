namespace Yubo.AI.Claw;

/// <summary>
/// Rollout 事件日志行。对应 SQLite rollout_events 表。
/// 替代 JSONL 文件，每行一个事件。
/// </summary>
public class RolloutEventRow
{
    public long Id { get; set; }
    public string SessionId { get; set; } = "";

    /// <summary>事件序号（每 session 从 0 递增）。</summary>
    public int Seq { get; set; }

    /// <summary>JSON type discriminator（如 "session_meta", "message" 等）。</summary>
    public string Type { get; set; } = "";

    /// <summary>RolloutItem 的完整 JSON 序列化。</summary>
    public string PayloadJson { get; set; } = "";

    /// <summary>Unix 毫秒时间戳。</summary>
    public long Timestamp { get; set; }
}
