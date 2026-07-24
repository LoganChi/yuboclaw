namespace Yubo.AI.Claw;

/// <summary>报告管线各阶段间的状态传递对象。</summary>
public sealed class ReportPhaseState
{
    // Phase 1 输出
    public string? SearchNotes { get; set; }
    /// <summary>Phase 0 财经行情预取：代码调 finance-report skill 的 fetch_quote.py 拿到的结构化行情 JSON，注入 Phase 1 prompt。</summary>
    public string? PrefetchedMarketData { get; set; }
    public List<SourceLink> SourceLinks { get; } = [];

    // Phase 2 输出
    public string? DocumentId { get; set; }
    public string? DocumentTitle { get; set; }
    public string? DocumentUrl { get; set; }
    public string? CoverImagePath { get; set; }
    /// <summary>Phase 2 生成的报告 markdown 正文。供 Phase 4 自然语言总结引用。</summary>
    public string? ReportContent { get; set; }

    // Phase 3 输出
    public List<string> InsertedImagePaths { get; } = [];
    public int ImagesInserted { get; set; }
}

public sealed class SourceLink
{
    public required string Title { get; init; }
    public required string Url { get; init; }
}

public enum ReportPhase
{
    None = 0,
    SearchDistill = 1,
    CreateDoc = 2,
    InsertImages = 3,
    Summarize = 4
}

/// <summary>报告管线最终返回结果。</summary>
public sealed class ReportResult
{
    public required bool Success { get; init; }
    public required string Summary { get; init; }
    public string? DocumentId { get; init; }
    public string? DocumentTitle { get; init; }
    public string? DocumentUrl { get; init; }
    public string? ErrorMessage { get; init; }
    public ReportPhase CompletedPhase { get; init; }

    public static ReportResult Failed(string error, ReportPhase phase) => new()
    {
        Success = false,
        Summary = $"报告生成失败（阶段 {phase}）：{error}",
        ErrorMessage = error,
        CompletedPhase = phase
    };
}
