namespace Yubo.AI.Claw;

public sealed class ToolSelector
{
    public IReadOnlyList<ITool> SelectTools(
        TurnContextRequest request,
        IReadOnlyList<ITool> tools,
        IReadOnlyDictionary<string, string>? exposureOverrides = null)
    {
        return tools
            .Where(t => GetEffectiveExposure(t, exposureOverrides) <= request.MaxToolExposure)
            .ToList();
    }

    private static ToolExposure GetEffectiveExposure(
        ITool tool,
        IReadOnlyDictionary<string, string>? exposureOverrides)
    {
        if (exposureOverrides is null || !exposureOverrides.TryGetValue(tool.Name, out var raw))
            return tool.Exposure;

        return raw.Trim().ToLowerInvariant() switch
        {
            "direct" => ToolExposure.Direct,
            "ondemand" => ToolExposure.OnDemand,
            "hidden" => ToolExposure.Hidden,
            _ => tool.Exposure
        };
    }
}
