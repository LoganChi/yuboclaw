namespace Yubo.AI.Claw;

public sealed class McpSelector
{
    /// <summary>
    /// Select MCP capabilities relevant to the current request.
    /// Currently returns all MCP descriptors from the catalog.
    /// TODO: Add request-based filtering when MCP routing is implemented
    /// (e.g., match by server affinity, tool availability, or profile overrides).
    /// </summary>
    public IReadOnlyList<CapabilityDescriptor> SelectCapabilities(
        TurnContextRequest _,
        CapabilityCatalog catalog)
    {
        return catalog.Descriptors
            .Where(d => d.Kind is CapabilityKind.McpServer or CapabilityKind.McpTool)
            .ToList();
    }
}
