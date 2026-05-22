using System.Text.Json;

namespace Yubo.AI.Claw;

/// <summary>
/// 跨通道消息工具。向特定通道和收件人发送消息。
/// 通过注入的 sendFunc 实现与具体通道的解耦。
/// </summary>
public sealed class MessageTool : IToolWithContext, IToolActionDescriptorProvider
{
    private readonly Func<OutboundMessage, ValueTask> _sendFunc;

    public MessageTool(Func<OutboundMessage, ValueTask> sendFunc) => _sendFunc = sendFunc;

    public string Name => "message";
    public string Description =>
        "Send messages to specific channels and recipients. " +
        "Action: send (dispatch a cross-channel message).";
    public string ParameterSchema => """
        {
            "type": "object",
            "properties": {
                "action": {
                    "type": "string",
                    "enum": ["send"],
                    "description": "The action to perform"
                },
                "channel_id": { "type": "string", "description": "Target channel ID (e.g. feishu, slack)" },
                "recipient_id": { "type": "string", "description": "Recipient ID within the channel" },
                "text": { "type": "string", "description": "Message text to send" },
                "subject": { "type": "string", "description": "Optional subject line" }
            },
            "required": ["action", "channel_id", "recipient_id", "text"]
        }
        """;

    public ValueTask<string> ExecuteAsync(string argumentsJson, CancellationToken ct)
        => new(ToolJson.Error("message requires execution context."));

    public async ValueTask<string> ExecuteAsync(string argumentsJson, ToolExecutionContext context, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
        var root = doc.RootElement;
        var action = root.GetString("action") ?? "";

        return action switch
        {
            "send" => await SendAsync(root, context, ct),
            _ => ToolJson.Error($"Unknown action '{action}'. Supported: send")
        };
    }

    public ToolActionDescriptor ResolveActionDescriptor(string argumentsJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(argumentsJson);
            var action = doc.RootElement.TryGetProperty("action", out var a) ? a.GetString() ?? "" : "";

            return action switch
            {
                "send" => new() { IsMutation = true, RequiresApproval = true, Summary = "Send cross-channel message" },
                _ => new() { IsMutation = false, Summary = $"Message ({action})" }
            };
        }
        catch
        {
            return new() { IsMutation = false, Summary = "Message (unknown action)" };
        }
    }

    private async ValueTask<string> SendAsync(JsonElement root, ToolExecutionContext context, CancellationToken ct)
    {
        var channelId = root.GetString("channel_id");
        if (string.IsNullOrWhiteSpace(channelId))
            return ToolJson.Error("'channel_id' is required for send action.");

        var recipientId = root.GetString("recipient_id");
        if (string.IsNullOrWhiteSpace(recipientId))
            return ToolJson.Error("'recipient_id' is required for send action.");

        var text = root.GetString("text");
        if (string.IsNullOrWhiteSpace(text))
            return ToolJson.Error("'text' is required for send action.");

        var message = new OutboundMessage
        {
            ChannelId = channelId,
            RecipientId = recipientId,
            Text = text,
            SessionId = context.Session.Id,
            Subject = root.GetString("subject")
        };

        await _sendFunc(message);

        return ToolJson.Serialize(new { status = "sent", channelId, recipientId });
    }
}
