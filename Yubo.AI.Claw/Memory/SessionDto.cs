namespace Yubo.AI.Claw;

public sealed class SessionDto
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
    public List<string> RecentActivatedSkills { get; set; } = [];
    public List<string> RecentActivatedTools { get; set; } = [];
    public List<string> RecentActivatedMcpCapabilities { get; set; } = [];
    public List<ChatTurnDto> History { get; set; } = [];
    public long UpdatedAt { get; set; }
}

public sealed class ChatTurnDto
{
    public string Role { get; set; } = "";
    public string Content { get; set; } = "";
    public long Timestamp { get; set; }
}
