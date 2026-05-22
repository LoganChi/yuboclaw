using System.Text.Json;

namespace Yubo.AI.Claw;

/// <summary>
/// 会话管理工具。列出活动会话、读取会话历史。
/// 基于 IMemoryStore 的 Session 存储能力实现。
/// </summary>
public sealed class SessionsTool : IToolWithContext
{
    private readonly IMemoryStore _store;

    public SessionsTool(IMemoryStore store) => _store = store;

    public string Name => "sessions";
    public string Description =>
        "Manage sessions. Actions: list (list active sessions), read (read session history by ID).";
    public string ParameterSchema => """
        {
            "type": "object",
            "properties": {
                "action": {
                    "type": "string",
                    "enum": ["list", "read"],
                    "description": "The action to perform"
                },
                "session_id": { "type": "string", "description": "Session ID to read (for read action)" }
            },
            "required": ["action"]
        }
        """;

    public ValueTask<string> ExecuteAsync(string argumentsJson, CancellationToken ct)
        => new(ToolJson.Error("sessions requires execution context."));

    public async ValueTask<string> ExecuteAsync(string argumentsJson, ToolExecutionContext context, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
        var root = doc.RootElement;
        var action = root.GetString("action") ?? "list";

        return action switch
        {
            "list" => await ListAsync(ct),
            "read" => await ReadAsync(root, ct),
            _ => ToolJson.Error($"Unknown action '{action}'. Supported: list, read")
        };
    }

    private async ValueTask<string> ListAsync(CancellationToken ct)
    {
        var sessionIds = await _store.ListSessionIdsAsync(ct);

        var sessions = new List<object>();
        foreach (var id in sessionIds)
        {
            var session = await _store.GetSessionAsync(id, ct);
            if (session is not null)
            {
                sessions.Add(new
                {
                    session.Id,
                    session.ChannelId,
                    session.SenderId,
                    historyCount = session.History.Count,
                    totalInputTokens = session.TotalInputTokens,
                    totalOutputTokens = session.TotalOutputTokens
                });
            }
        }

        return ToolJson.Serialize(new { sessions });
    }

    private async ValueTask<string> ReadAsync(JsonElement root, CancellationToken ct)
    {
        var sessionId = root.GetString("session_id");
        if (string.IsNullOrWhiteSpace(sessionId))
            return ToolJson.Error("'session_id' is required for read action.");

        var session = await _store.GetSessionAsync(sessionId, ct);
        if (session is null)
            return ToolJson.Error($"Session '{sessionId}' not found.");

        var history = session.History.Select(h => new
        {
            h.Role,
            h.Content,
            timestamp = h.Timestamp.ToUnixTimeMilliseconds()
        }).ToArray();

        return ToolJson.Serialize(new
        {
            session.Id,
            session.ChannelId,
            session.SenderId,
            history
        });
    }
}
