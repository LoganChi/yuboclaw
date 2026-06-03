namespace Yubo.AI.Claw;

public sealed class McpCatalogRefreshResult
{
    public required IReadOnlyList<string> RefreshedServers { get; init; }
    public required IReadOnlyList<string> FailedServers { get; init; }
    public required IReadOnlyList<string> ToolDescriptors { get; init; }
}
