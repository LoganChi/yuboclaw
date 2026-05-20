namespace Yubo.AI.Claw;

/// <summary>
/// Web 搜索配置：支持 Tavily / Brave / SearXNG 后端。
/// </summary>
public sealed class WebSearchConfig
{
    public string Provider { get; init; } = "tavily";
    public string? ApiKey { get; init; }
    public string? Endpoint { get; init; }
    public int MaxResults { get; init; } = 5;
}
