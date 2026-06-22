namespace Yubo.AI.Claw;

/// <summary>
/// Web 搜索配置：支持 Tavily / Brave / SearXNG 后端。
/// 支持多 key 轮询：Tavily 与 Brave 可配置 ApiKeys 列表，
/// 由 SearchKeyRotator 实现 round-robin + 429 冷却 + 配额隔离。
/// </summary>
public sealed class WebSearchConfig
{
    public string Provider { get; init; } = "tavily";

    /// <summary>
    /// 单 key（向后兼容）。若同时配置了 ApiKeys，两者会被合并去重。
    /// </summary>
    public string? ApiKey { get; init; }

    /// <summary>
    /// 多 key 列表（推荐）。生效优先于 ApiKey。
    /// </summary>
    public IList<string> ApiKeys { get; init; } = Array.Empty<string>();

    /// <summary>
    /// 命中 429 时单个 key 的默认冷却秒数。
    /// 若响应带 Retry-After 头则用响应值。
    /// </summary>
    public int KeyCooldownSeconds { get; init; } = 60;

    public string? Endpoint { get; init; }
    public int MaxResults { get; init; } = 5;

    /// <summary>
    /// 合并 ApiKey + ApiKeys，去重去空，供 Tool 内部使用。
    /// </summary>
    public IReadOnlyList<string> EffectiveApiKeys()
    {
        var list = new List<string>(ApiKeys.Count + 1);
        foreach (var k in ApiKeys)
        {
            if (!string.IsNullOrWhiteSpace(k) && !list.Contains(k))
                list.Add(k);
        }
        if (!string.IsNullOrWhiteSpace(ApiKey) && !list.Contains(ApiKey))
            list.Add(ApiKey);
        return list;
    }
}
