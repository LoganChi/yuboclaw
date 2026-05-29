namespace Yubo.AI.Claw;

/// <summary>
/// Session 的 JSON 序列化 DTO。与运行时 Session 解耦，
/// 确保持久化格式稳定，不受运行时实现变化影响。
/// </summary>
public sealed class SessionDto
{
    public string Id { get; set; } = "";
    public string ChannelId { get; set; } = "";
    public string SenderId { get; set; } = "";
    public string Title { get; set; } = "";
    public int TotalInputTokens { get; set; }
    public int TotalOutputTokens { get; set; }
    public int LastKnownContextTokens { get; set; }
    public List<ChatTurnDto> History { get; set; } = [];
    public long UpdatedAt { get; set; }
}

public sealed class ChatTurnDto
{
    public string Role { get; set; } = "";
    public string Content { get; set; } = "";
    public long Timestamp { get; set; }
}
