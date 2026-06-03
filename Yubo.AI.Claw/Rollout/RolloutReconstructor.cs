using Microsoft.EntityFrameworkCore;

namespace Yubo.AI.Claw;

public static class RolloutReconstructor
{
    public static async ValueTask<Session?> ReconstructAsync(
        IDbContextFactory<ClawDbContext> factory, string sessionId, CancellationToken ct)
    {
        try
        {
            var items = await RolloutReader.ReadAllAsync(factory, sessionId, ct);
            if (items.Count == 0)
                return null;

            return ReconstructFromItems(items);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[RolloutReconstructor] 重建失败: {ex.Message}");
            return null;
        }
    }

    public static async ValueTask<Session?> ReconstructFromFileAsync(string jsonlPath, CancellationToken ct)
    {
        if (!File.Exists(jsonlPath))
            return null;

        try
        {
            var items = await RolloutReader.ReadAllFromFileAsync(jsonlPath, ct);
            if (items.Count == 0)
                return null;

            return ReconstructFromItems(items);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[RolloutReconstructor] 文件重建失败: {ex.Message}");
            return null;
        }
    }

    internal static Session? ReconstructFromItems(List<RolloutItem> items)
    {
        var meta = items.OfType<SessionMetaItem>().FirstOrDefault();
        if (meta is null)
            return null;

        List<ChatTurn> baseHistory = [];
        var suffixStartIndex = 0;

        for (var i = items.Count - 1; i >= 0; i--)
        {
            if (items[i] is CompactedRolloutItem compacted)
            {
                if (compacted.ReplacementHistory is not null)
                {
                    baseHistory = compacted.ReplacementHistory
                        .Select(message => new ChatTurn(message.Role, message.Content, message.Timestamp))
                        .ToList();
                }

                suffixStartIndex = i + 1;
                break;
            }
        }

        for (var i = suffixStartIndex; i < items.Count; i++)
        {
            if (items[i] is MessageItem message)
            {
                baseHistory.Add(new ChatTurn(message.Role, message.Content, message.Timestamp));
            }
        }

        var totalInput = 0;
        var totalOutput = 0;
        var lastContext = 0;
        List<string> recentActivatedSkills = [];
        List<string> recentActivatedTools = [];
        List<string> recentActivatedMcpCapabilities = [];

        foreach (var item in items)
        {
            if (item is TurnContextItem context)
            {
                totalInput = context.TotalInputTokens;
                totalOutput = context.TotalOutputTokens;
                lastContext = context.ContextTokens;

                if (context.Plan?.ExpandedSkills is { Count: > 0 })
                    recentActivatedSkills = context.Plan.ExpandedSkills.ToList();

                if (context.Plan?.VisibleTools is { Count: > 0 })
                    recentActivatedTools = context.Plan.VisibleTools.ToList();

                if (context.Plan?.McpCapabilities is { Count: > 0 })
                    recentActivatedMcpCapabilities = context.Plan.McpCapabilities.ToList();
            }
        }

        return Session.FromRollout(
            meta.SessionId,
            meta.ChannelId,
            meta.SenderId,
            totalInput,
            totalOutput,
            lastContext,
            baseHistory,
            recentActivatedSkills,
            recentActivatedTools,
            recentActivatedMcpCapabilities);
    }
}
