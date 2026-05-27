using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Yubo.AI.Claw;

/// <summary>
/// Rollout 事件读取器。从 SQLite rollout_events 表读取事件。
/// </summary>
public sealed class RolloutReader
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = null
    };

    /// <summary>从 SQLite 读取指定 Session 的所有 Rollout 事件。</summary>
    public static async ValueTask<List<RolloutItem>> ReadAllAsync(
        IDbContextFactory<ClawDbContext> factory, string sessionId, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);

        var rows = await db.RolloutEvents
            .Where(e => e.SessionId == sessionId)
            .OrderBy(e => e.Seq)
            .ToListAsync(ct);

        var items = new List<RolloutItem>();
        foreach (var row in rows)
        {
            var item = DeserializeEvent(row.Type, row.PayloadJson);
            if (item is not null)
                items.Add(item);
        }

        return items;
    }

    /// <summary>从 JSONL 文件读取（兼容旧数据迁移）。</summary>
    public static async ValueTask<List<RolloutItem>> ReadAllFromFileAsync(string filePath, CancellationToken ct)
    {
        if (!File.Exists(filePath))
            return [];

        var items = new List<RolloutItem>();
        await foreach (var line in File.ReadLinesAsync(filePath, ct))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;

            try
            {
                var item = JsonSerializer.Deserialize<RolloutItem>(line, JsonOptions);
                if (item is not null)
                    items.Add(item);
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException)
            {
                // 跳过无法解析的行
            }
        }

        return items;
    }

    /// <summary>获取指定 Session 的最大 Seq 值（用于断点续写）。</summary>
    public static async ValueTask<int> GetMaxSeqAsync(
        IDbContextFactory<ClawDbContext> factory, string sessionId, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);

        var maxSeq = await db.RolloutEvents
            .Where(e => e.SessionId == sessionId)
            .MaxAsync(e => (int?)e.Seq, ct);

        return maxSeq ?? -1;
    }

    private static RolloutItem? DeserializeEvent(string type, string payload)
    {
        try
        {
            return type switch
            {
                nameof(SessionMetaItem) => JsonSerializer.Deserialize<SessionMetaItem>(payload, JsonOptions),
                nameof(MessageItem) => JsonSerializer.Deserialize<MessageItem>(payload, JsonOptions),
                nameof(ToolCallItem) => JsonSerializer.Deserialize<ToolCallItem>(payload, JsonOptions),
                nameof(ToolResultItem) => JsonSerializer.Deserialize<ToolResultItem>(payload, JsonOptions),
                nameof(CompactedRolloutItem) => JsonSerializer.Deserialize<CompactedRolloutItem>(payload, JsonOptions),
                nameof(TurnContextItem) => JsonSerializer.Deserialize<TurnContextItem>(payload, JsonOptions),
                _ => null
            };
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            return null;
        }
    }
}
