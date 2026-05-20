namespace Yubo.AI.Claw;

public sealed class ChatTurn
{
    public string Role { get; }
    public string Content { get; }
    public DateTimeOffset Timestamp { get; }

    private ChatTurn(string role, string content)
    {
        Role = role;
        Content = content;
        Timestamp = DateTimeOffset.UtcNow;
    }

    public static ChatTurn User(string content) => new("user", content);
    public static ChatTurn Assistant(string content) => new("assistant", content);
    public static ChatTurn System(string content) => new("system", content);
}
