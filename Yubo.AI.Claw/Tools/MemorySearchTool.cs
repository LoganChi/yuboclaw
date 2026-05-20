using System.Text;
using System.Text.Json;

namespace Yubo.AI.Claw;

/// <summary>
/// 搜索持久化记忆笔记。支持关键词匹配和前缀过滤。
/// </summary>
public sealed class MemorySearchTool : ITool
{
    private readonly IMemoryStore _store;

    public MemorySearchTool(IMemoryStore store) => _store = store;

    public string Name => "memory_search";
    public string Description =>
        "Search persistent memory notes by keyword. Useful for recalling prior decisions and preferences.";
    public string ParameterSchema =>
        """{"type":"object","properties":{"query":{"type":"string","description":"Search query"},"prefix":{"type":"string","description":"Optional key prefix filter"},"limit":{"type":"integer","description":"Max results (default 10)"}},"required":["query"]}""";

    public async ValueTask<string> ExecuteAsync(string argumentsJson, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(argumentsJson);
        var query = doc.RootElement.GetProperty("query").GetString() ?? "";
        if (string.IsNullOrWhiteSpace(query))
            return "Error: query is required.";

        var prefix = doc.RootElement.TryGetProperty("prefix", out var p) ? p.GetString() : "";
        var limit = doc.RootElement.TryGetProperty("limit", out var l) ? l.GetInt32() : 10;
        limit = Math.Clamp(limit, 1, 50);

        // 列出所有匹配前缀的笔记
        var keys = string.IsNullOrEmpty(prefix)
            ? await ListAllKeys(ct)
            : await _store.ListNotesWithPrefixAsync(prefix, ct);

        // 逐个加载并匹配关键词
        var sb = new StringBuilder();
        var matchCount = 0;

        foreach (var key in keys)
        {
            if (matchCount >= limit) break;

            var content = await _store.LoadNoteAsync(key, ct);
            if (content is not null && content.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                matchCount++;
                sb.AppendLine($"- {key}");
                sb.AppendLine($"  {Truncate(content, 200)}");
            }
        }

        if (matchCount == 0)
            return "No matching memory notes found.";

        sb.Insert(0, $"Matches: {matchCount}\n");
        return sb.ToString().TrimEnd();
    }

    private async Task<IReadOnlyList<string>> ListAllKeys(CancellationToken ct)
    {
        return await _store.ListNotesWithPrefixAsync("", ct);
    }

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..max] + "…";
}
