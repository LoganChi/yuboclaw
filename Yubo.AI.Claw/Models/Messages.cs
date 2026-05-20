namespace Yubo.AI.Claw;

public sealed class InboundMessage
{
    public string ChannelId { get; init; } = "";
    public string SenderId { get; init; } = "";
    public string Text { get; init; } = "";
    public string? MessageId { get; init; }
    public string? ReplyToMessageId { get; init; }
    public bool IsGroup { get; init; }
    public string? GroupId { get; init; }
    public string? GroupName { get; init; }
    public string? MediaType { get; init; }
    public string? MediaUrl { get; init; }
    public string? MediaMimeType { get; init; }
    public string? Event { get; init; }
    public string? ValueJson { get; init; }
    public string? ApprovalId { get; init; }
    public bool? Approved { get; init; }
    public bool RequestCancellation { get; init; }
}

public sealed class OutboundMessage
{
    public string ChannelId { get; init; } = "";
    public string RecipientId { get; init; } = "";
    public string Text { get; init; } = "";
    public string? ReplyToMessageId { get; init; }
    public string? SessionId { get; init; }
    public string? Subject { get; init; }
}
