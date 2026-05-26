namespace Yubo.AI.Claw;

public sealed class ChatTurn
{
    public string Role { get; }
    public string Content { get; }
    public DateTimeOffset Timestamp { get; }

    internal ChatTurn(string role, string content, DateTimeOffset timestamp)
    {
        Role = role;
        Content = content;
        Timestamp = timestamp;
    }

    private ChatTurn(string role, string content)
        : this(role, content, DateTimeOffset.UtcNow) { }

    public static ChatTurn User(string content) => new("user", content);
    public static ChatTurn Assistant(string content) => new("assistant", content);
    public static ChatTurn System(string content) => new("system", content);

    internal static ChatTurn FromDto(ChatTurnDto dto)
    {
        var timestamp = DateTimeOffset.FromUnixTimeMilliseconds(dto.Timestamp);
        return new ChatTurn(dto.Role, dto.Content, timestamp);
    }
}
