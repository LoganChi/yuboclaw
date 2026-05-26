using Yubo.AI.Claw;

namespace Yubo.AI.Claw.Web.Hooks;

/// <summary>每轮工具调用打印进度到控制台，并支持文档创建即时通知</summary>
public sealed class ConsoleProgressHook : IToolHook
{
    private int _step;
    public string Name => "console_progress";

    /// <summary>文档创建即时通知回调：(docId, docTitle, ct) => ValueTask</summary>
    public Func<string, string, CancellationToken, ValueTask>? OnDocCreated { get; set; }

    public ValueTask<HookResult> BeforeExecuteAsync(string toolName, string arguments, CancellationToken ct)
    {
        _step++;
        var shortArgs = arguments.Length > 120 ? arguments[..120] + "..." : arguments;
        Console.WriteLine($"  [步骤 {_step}] 调用: {toolName}  {shortArgs}");
        return new(HookResult.Allow());
    }

    public async ValueTask AfterExecuteAsync(string toolName, string arguments, string result, TimeSpan duration, bool failed, CancellationToken ct)
    {
        var status = failed ? "失败" : "完成";
        var preview = result.Length > 100 ? result[..100] + "..." : result;
        Console.WriteLine($"           {status} ({duration.TotalMilliseconds:F0}ms) → {preview}");

        // 检测 feishu_cli create_doc 成功 → 立即通知用户
        if (!failed && toolName == "feishu_cli" && OnDocCreated is not null
            && result.Contains("\"ok\":true") && result.Contains("doc_id"))
        {
            try
            {
                var docId = ExtractJsonValue(result, "doc_id");
                var docTitle = ExtractJsonValue(arguments, "title") ?? "报告";
                if (docId is not null)
                {
                    await OnDocCreated(docId, docTitle, ct);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ConsoleProgressHook] 即时通知失败: {ex.Message}");
            }
        }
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
}
