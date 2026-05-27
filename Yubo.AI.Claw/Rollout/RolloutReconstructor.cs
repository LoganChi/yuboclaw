namespace Yubo.AI.Claw;

/// <summary>
/// 从 JSONL Rollout 文件重建 Session 的反向扫描算法。
/// 参考 Codex 的 rollout_reconstruction.rs：
/// 1. 反向扫描找到最新 CompactedItem 的 ReplacementHistory 作为基础
/// 2. 从该点前向 replay 后续 MessageItem
/// 3. 构建 ChatTurn 列表 → 构建完整 Session
/// </summary>
public static class RolloutReconstructor
{
    /// <summary>
    /// 从 JSONL 文件重建 Session。
    /// </summary>
    public static async ValueTask<Session?> ReconstructAsync(string jsonlPath, CancellationToken ct)
    {
        if (!File.Exists(jsonlPath))
            return null;

        try
        {
            var items = await RolloutReader.ReadAllAsync(jsonlPath, ct);
            if (items.Count == 0)
                return null;

            return ReconstructFromItems(items);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[RolloutReconstructor] 重建失败，将回退到 JSON 快照: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// 从已加载的 RolloutItem 列表重建 Session。
    /// 核心算法：反向扫描找最新 CompactedItem，正向 replay 后续内容。
    /// </summary>
    internal static Session? ReconstructFromItems(List<RolloutItem> items)
    {
        // 提取 SessionMeta（首行）
        var meta = items.OfType<SessionMetaItem>().FirstOrDefault();
        if (meta is null)
            return null;

        // 反向扫描：找到最新的 CompactedRolloutItem
        List<ChatTurn> baseHistory = [];
        int suffixStartIndex = 0;

        for (var i = items.Count - 1; i >= 0; i--)
        {
            if (items[i] is CompactedRolloutItem compacted)
            {
                // 找到最新的 CompactedItem
                if (compacted.ReplacementHistory is not null)
                {
                    baseHistory = compacted.ReplacementHistory
                        .Select(m => new ChatTurn(m.Role, m.Content, m.Timestamp))
                        .ToList();
                }
                suffixStartIndex = i + 1;
                break;
            }
        }

        // 如果没有找到 CompactedItem，suffixStartIndex = 0，baseHistory 为空
        // 正向 replay：从 suffixStartIndex 开始收集所有 MessageItem
        for (var i = suffixStartIndex; i < items.Count; i++)
        {
            if (items[i] is MessageItem msg)
            {
                baseHistory.Add(new ChatTurn(msg.Role, msg.Content, msg.Timestamp));
            }
        }

        // 提取 token 统计：取最后一个 TurnContextItem 的累计值
        int totalInput = 0, totalOutput = 0, lastContext = 0;
        foreach (var item in items)
        {
            if (item is TurnContextItem ctx)
            {
                totalInput = ctx.TotalInputTokens;
                totalOutput = ctx.TotalOutputTokens;
                lastContext = ctx.ContextTokens;
            }
        }

        return Session.FromRollout(meta.SessionId, meta.ChannelId, meta.SenderId,
            totalInput, totalOutput, lastContext, baseHistory);
    }
}
