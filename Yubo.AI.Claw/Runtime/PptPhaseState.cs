namespace Yubo.AI.Claw;

public sealed class PptPhaseState
{
    public string? DocumentId { get; set; }
    public string? DocumentTitle { get; set; }
    public string? DocumentContent { get; set; }
    public List<DocumentSection> Sections { get; set; } = [];
    public string? CondensedOutline { get; set; }
    public string? PptScriptContent { get; set; }
    public string? PptFilePath { get; set; }
    public string? PptFileUrl { get; set; }
}

public sealed class DocumentSection
{
    public string Title { get; set; } = "";
    public string Content { get; set; } = "";
}
