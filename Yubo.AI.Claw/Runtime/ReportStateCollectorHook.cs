using System.Text.RegularExpressions;

namespace Yubo.AI.Claw;

/// <summary>
/// 报告管线专用 Hook。在工具执行后收集 document_id、image 路径等结构化状态。
/// 比从 session history 正则提取更可靠。
/// </summary>
public sealed class ReportStateCollectorHook : IToolHook
{
    public string Name => "report_state_collector";

    public string? LastDocumentId { get; private set; }
    public string? LastDocumentTitle { get; private set; }
    public string? LastImagePath { get; private set; }
    public List<string> CollectedImagePaths { get; } = [];
    public List<SourceLink> CollectedSourceLinks { get; } = [];

    /// <summary>重置图片收集（Phase 间切换时使用）。</summary>
    public void ResetImages()
    {
        LastImagePath = null;
        CollectedImagePaths.Clear();
    }

    public ValueTask<HookResult> BeforeExecuteAsync(
        string toolName, string arguments, CancellationToken ct)
        => new(HookResult.Allow());

    public ValueTask AfterExecuteAsync(
        string toolName, string arguments, string result,
        TimeSpan duration, bool failed, CancellationToken ct)
    {
        if (failed) return ValueTask.CompletedTask;

        if (toolName == "feishu_cli"
            && result.Contains("\"ok\"") && result.Contains("true")
            && result.Contains("document_id"))
        {
            LastDocumentId = ExtractJsonValue(result, "document_id");
            LastDocumentTitle = ExtractJsonValue(result, "title")
                                ?? ExtractJsonValue(arguments, "title");
        }

        if (toolName == "image_gen" && result.Contains("Saved to:"))
        {
            var path = ExtractPathAfterPrefix(result, "Saved to:");
            if (path is not null)
            {
                LastImagePath = path;
                CollectedImagePaths.Add(path);
            }
        }

        // 从 web_search 结果中提取来源链接
        if (toolName == "web_search")
        {
            CollectSourceLinks(result);
        }

        return ValueTask.CompletedTask;
    }

    private static string? ExtractJsonValue(string json, string key)
    {
        var pattern = $"\"{key}\"";
        var idx = json.IndexOf(pattern, StringComparison.Ordinal);
        if (idx < 0) return null;
        var colon = json.IndexOf(':', idx + pattern.Length);
        if (colon < 0) return null;
        var start = json.IndexOf('"', colon + 1);
        if (start < 0) return null;
        var end = json.IndexOf('"', start + 1);
        if (end < 0) return null;
        return json[(start + 1)..end];
    }

    private static string? ExtractPathAfterPrefix(string text, string prefix)
    {
        var idx = text.IndexOf(prefix, StringComparison.Ordinal);
        if (idx < 0) return null;
        var start = idx + prefix.Length;
        var end = text.IndexOfAny(['\r', '\n'], start);
        var value = end < 0 ? text[start..] : text[start..end];
        return value.Trim();
    }

    /// <summary>
    /// 从 web_search 格式化结果中提取来源链接。
    /// 结果格式：[N] Title\n    URL\n    Snippet
    /// </summary>
    private void CollectSourceLinks(string result)
    {
        var seen = new HashSet<string>(CollectedSourceLinks.Select(s => s.Url), StringComparer.OrdinalIgnoreCase);
        var lines = result.Split('\n');
        string? pendingTitle = null;

        foreach (var rawLine in lines)
        {
            var line = rawLine.TrimEnd('\r');
            // 匹配 [N] Title 行
            if (line.StartsWith('[') && line.IndexOf(']') is var bracketEnd && bracketEnd > 0)
            {
                pendingTitle = line[(bracketEnd + 1)..].Trim();
                continue;
            }

            // 匹配 URL 行（以 http 开头，紧跟在标题行后面）
            if (pendingTitle is not null && line.StartsWith("    http", StringComparison.OrdinalIgnoreCase))
            {
                var url = line.Trim();
                if (!string.IsNullOrEmpty(url) && seen.Add(url))
                {
                    CollectedSourceLinks.Add(new SourceLink
                    {
                        Title = string.IsNullOrWhiteSpace(pendingTitle) ? url : pendingTitle,
                        Url = url
                    });
                }
                pendingTitle = null;
            }
            else if (line.Length == 0 || !line.StartsWith(' '))
            {
                pendingTitle = null;
            }
        }
    }
}
