namespace Yubo.AI.Claw;

/// <summary>
/// Session 元数据 + 历史快照（JSON 列）。
/// 对应 SQLite sessions 表。
/// </summary>
public class SessionRow
{
    public string Id { get; set; } = "";
    public string ChannelId { get; set; } = "";
    public string SenderId { get; set; } = "";
    public string Title { get; set; } = "";
    public int TotalInputTokens { get; set; }
    public int TotalOutputTokens { get; set; }
    public int LastKnownContextTokens { get; set; }

    /// <summary>List&lt;ChatTurnDto&gt; 的 JSON 序列化。</summary>
    public string HistoryJson { get; set; } = "[]";

    public long CreatedAt { get; set; }
    public long UpdatedAt { get; set; }
}
