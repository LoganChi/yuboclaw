using System.Text;
using System.Text.Json;

namespace Yubo.AI.Claw;

/// <summary>
/// 搜索持久化记忆笔记。使用 IMemoryStore.SearchNotesAsync 进行关键词匹配。
/// </summary>
public sealed class MemorySearchTool : ITool
{
    private readonly IMemoryStore _store;

    public MemorySearchTool(IMemoryStore store) => _store = store;

    public string Name => "memory_search";
    public ToolExposure Exposure => ToolExposure.OnDemand;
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

        var prefix = doc.RootElement.TryGetProperty("prefix", out var p) ? p.GetString() : null;
        var limit = doc.RootElement.TryGetProperty("limit", out var l) ? l.GetInt32() : 10;
        limit = Math.Clamp(limit, 1, 50);

        var results = await _store.SearchNotesAsync(query, prefix, limit, ct);

        if (results.Count == 0)
            return "No matching memory notes found.";

        var sb = new StringBuilder();
        sb.AppendLine($"Matches: {results.Count}");

        foreach (var result in results)
        {
            sb.AppendLine($"- {result.Key} (score: {result.Score:F2})");
            sb.AppendLine($"  {result.Content}");
        }

        return sb.ToString().TrimEnd();
    }
}
