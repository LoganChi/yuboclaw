namespace Yubo.AI.Claw;

public class SessionRow
{
    public string Id { get; set; } = "";
    public string ChannelId { get; set; } = "";
    public string SenderId { get; set; } = "";
    public string Title { get; set; } = "";
    public string PromptProfileId { get; set; } = "";
    public string SessionPromptNote { get; set; } = "";
    public int TotalInputTokens { get; set; }
    public int TotalOutputTokens { get; set; }
    public int LastKnownContextTokens { get; set; }
    public long LastActivityTime { get; set; }
    public string HistoryJson { get; set; } = "[]";
    public long CreatedAt { get; set; }
    public long UpdatedAt { get; set; }
}
