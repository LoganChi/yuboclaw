namespace Yubo.AI.Claw;

public static class McpToolCatalogPersistence
{
    public const string DynamicCatalogNoteKey = "mcp_tool_catalog:dynamic";

    public static async ValueTask<McpToolCatalog> LoadAsync(IMemoryStore store, CancellationToken ct)
    {
        var json = await store.LoadNoteAsync(DynamicCatalogNoteKey, ct);
        return McpToolCatalog.FromJson(json);
    }

    public static async ValueTask SaveAsync(IMemoryStore store, McpToolCatalog catalog, CancellationToken ct)
    {
        if (catalog.IsEmpty)
            return;

        await store.SaveNoteAsync(DynamicCatalogNoteKey, catalog.ToJson(), ct);
    }
}
