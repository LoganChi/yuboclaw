namespace Yubo.AI.Claw;

/// <summary>
/// 记忆生命周期管理器 — 扫描 Notes，生成索引，清理过期数据。
/// </summary>
public sealed class MemoryManager
{
    private const string IndexKey = "organizer:memory-index";

    private readonly IMemoryStore _memoryStore;

    public MemoryManager(IMemoryStore memoryStore)
    {
        _memoryStore = memoryStore;
    }

    /// <summary>
    /// 生成全量 Note 索引并清理过期数据。
    /// </summary>
    public async Task MaintainAsync(CancellationToken ct)
    {
        // 1. 生成 Note 索引
        await BuildIndexAsync(ct);

        // 2. 清理过期数据（委托给 SweepAsync）
        var swept = await _memoryStore.SweepAsync(ct);
        if (swept > 0)
            Console.WriteLine($"[SleepOrganizer] 清理了 {swept} 条过期数据");
    }

    private async Task BuildIndexAsync(CancellationToken ct)
    {
        // 批量加载所有 organizer: 开头的 note（单次查询，避免 N+1）
        var notes = await _memoryStore.LoadNotesWithPrefixAsync("organizer:", ct);

        // 按类别分组
        var categories = new Dictionary<string, List<(string Key, string Content)>>();

        // 排除索引文件自身
        foreach (var (key, content) in notes)
        {
            if (key == IndexKey) continue;

            var parts = key.Split(':');
            if (parts.Length < 2) continue;

            var category = parts[1];
            if (!categories.ContainsKey(category))
                categories[category] = [];

            categories[category].Add((key, content));
        }

        // 生成索引文档
        var index = new System.Text.StringBuilder();
        index.AppendLine("# Memory Note 索引");
        index.AppendLine($"> 更新时间: {DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm}");
        index.AppendLine($"> 总 Note 数: {notes.Count}");
        index.AppendLine();

        foreach (var (category, items) in categories.OrderBy(c => c.Key))
        {
            index.AppendLine($"## {category} ({items.Count})");
            foreach (var (key, content) in items)
            {
                var title = ExtractTitle(content) ?? key;
                index.AppendLine($"- `{key}` — {title}");
            }
            index.AppendLine();
        }

        await _memoryStore.SaveNoteAsync(IndexKey, index.ToString(), ct);
        Console.WriteLine($"[SleepOrganizer] Note索引已更新，共 {notes.Count} 条");
    }

    private static string? ExtractTitle(string? content)
    {
        if (string.IsNullOrEmpty(content)) return null;

        // 取第一行 # 标题
        foreach (var line in content.Split('\n'))
        {
            var trimmed = line.TrimStart();
            if (trimmed.StartsWith("# "))
                return trimmed[2..].Trim();
        }

        // 取第一行 > 引用
        foreach (var line in content.Split('\n'))
        {
            var trimmed = line.TrimStart();
            if (trimmed.StartsWith("> "))
                return trimmed[2..].Trim();
        }

        return null;
    }
}
