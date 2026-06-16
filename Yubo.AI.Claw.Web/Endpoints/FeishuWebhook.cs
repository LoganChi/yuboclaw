using System.Collections.Concurrent;
using Yubo.AI.Claw;
using Yubo.AI.Claw.Web.Hooks;

namespace Yubo.AI.Claw.Web.Endpoints;

public static class FeishuWebhookEndpoints
{
    public static void MapFeishuWebhook(this WebApplication app,
        FeishuChannel feishuChannel,
        TurnContextRuntimeFactory runtimeFactory,
        SessionManager sessionManager,
        RolloutStore rolloutStore,
        ConcurrentDictionary<string, SemaphoreSlim> chatLocks,
        Func<string, string, CancellationToken, ValueTask>? onDocCreated,
        ReportOrchestrator reportOrchestrator,
        PptOrchestrator pptOrchestrator)
    {
        app.MapPost("/api/feishu/webhook", async (HttpContext ctx) =>
        {
            using var reader = new StreamReader(ctx.Request.Body);
            var body = await reader.ReadToEndAsync(ctx.RequestAborted);
            Console.WriteLine($"[FeishuWebhook] request: {Truncate(body, 500)}");

            var result = await feishuChannel.HandleWebhookAsync(body, ctx.RequestAborted);
            if (result.Challenge is not null)
            {
                ctx.Response.ContentType = "application/json";
                await ctx.Response.WriteAsync($"{{\"challenge\":\"{result.Challenge}\"}}", ctx.RequestAborted);
                return;
            }

            if (!result.IsMessageEvent || result.IsBotEvent || string.IsNullOrWhiteSpace(result.Text))
                return;

            var chatId = result.ChatId!;
            var text = result.Text;

            _ = Task.Run(async () =>
            {
                var sem = chatLocks.GetOrAdd(chatId, _ => new SemaphoreSlim(1, 1));
                await sem.WaitAsync();
                RolloutWriter? rolloutWriter = null;

                var ct = CancellationToken.None;

                try
                {
                    var sessionId = $"feishu:{chatId}";
                    var session = await sessionManager.GetOrCreateAsync(sessionId, "feishu", chatId, CancellationToken.None);
                    rolloutWriter = rolloutStore.GetOrCreateWriter(session.Id);

                    var effectiveText = IsContinueRequest(text)
                        ? "用户要求继续。请基于现有上下文继续，不要重复已完成工作。"
                        : text;

                    var earlyNotified = false;
                    var reply = await RunWithAutoContinueAsync(
                        runtimeFactory,
                        reportOrchestrator,
                        pptOrchestrator,
                        session,
                        effectiveText,
                        text, // 原始文本，PPT 流程用来提取文档引用
                        rolloutWriter,
                        ct,
                        hooks =>
                        {
                            var progressHook = hooks.OfType<ConsoleProgressHook>().FirstOrDefault();
                            if (progressHook is null || onDocCreated is null)
                                return;

                            progressHook.OnDocCreated = async (docId, docTitle, innerCt) =>
                            {
                                var docUrl = $"https://www.feishu.cn/docx/{docId}";
                                var notifyMsg = $"文档已创建，正在生成配图...\n[{docTitle}]({docUrl})";
                                await feishuChannel.SendAsync(chatId, notifyMsg, innerCt);
                                earlyNotified = true;
                            };
                        });

                    await sessionManager.SaveAsync(session, CancellationToken.None);

                    if (reply.Contains("repetition_detected") || reply.Contains("max iterations exceeded"))
                    {
                        await feishuChannel.SendAsync(chatId, "流程中断。回复\"继续\"可从中断处恢复。", CancellationToken.None);
                        return;
                    }

                    if (earlyNotified)
                    {
                        await feishuChannel.SendAsync(chatId, "报告配图已全部插入完成。", CancellationToken.None);
                    }
                    else
                    {
                        await feishuChannel.SendAsync(chatId, reply, CancellationToken.None);
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[FeishuWebhook] failed: {ex}");
                    await feishuChannel.SendAsync(chatId, "处理出错，回复\"继续\"可重试。", CancellationToken.None);
                }
                finally
                {
                    if (rolloutWriter is not null)
                        await rolloutWriter.FlushAsync();
                    sem.Release();
                }
            }, CancellationToken.None);
        });
    }

    private static async Task<string> RunWithAutoContinueAsync(
        TurnContextRuntimeFactory runtimeFactory,
        ReportOrchestrator reportOrchestrator,
        PptOrchestrator pptOrchestrator,
        Session session,
        string userText,
        string originalText,
        RolloutWriter? rolloutWriter,
        CancellationToken ct,
        Action<IReadOnlyList<IToolHook>>? configureHooks)
    {
        const int maxAttempts = 3;

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                var msg = attempt == 0
                    ? userText
                    : "之前的操作因网络问题中断了，请继续完成未完成的工作，不要重复已完成的部分。";

                var execution = await runtimeFactory.CreateAsync(session, msg);
                configureHooks?.Invoke(execution.Hooks);
                execution.Runtime.SetRolloutWriter(rolloutWriter);
                session.SetRecentActivatedSkills(execution.Plan.Skills.Select(skill => skill.Name));

                var isReportFlow = execution.Plan.PromptModules
                    .Any(m => m.Name.Equals("report-flow", StringComparison.OrdinalIgnoreCase));

                var isPptRequest = execution.Plan.Skills
                    .Any(s => s.Name.Equals("pptx", StringComparison.OrdinalIgnoreCase));

                // 路由意图验证：SkillSelector / PromptModuleSelector 可能因 session 历史污染误判，
                // 必须用户当前消息实际包含相关关键词才走确定性管线
                var routingText = (attempt == 0 ? originalText : msg).ToLowerInvariant();
                if (isPptRequest)
                {
                    var pptKeywords = new[] { "ppt", "pptx", "deck", "slides", "presentation", "幻灯片", "演示文稿" };
                    isPptRequest = pptKeywords.Any(k => routingText.Contains(k));
                }
                if (isReportFlow)
                {
                    var reportKeywords = new[] { "report", "brief", "summary", "日报", "周报", "报告", "摘要", "分析报告", "写报告", "生成报告" };
                    isReportFlow = reportKeywords.Any(k => routingText.Contains(k));
                }

                rolloutWriter?.Enqueue(new TurnContextItem
                {
                    TurnNumber = 0,
                    TotalInputTokens = session.TotalInputTokens,
                    TotalOutputTokens = session.TotalOutputTokens,
                    ContextTokens = session.LastKnownContextTokens,
                    Plan = TurnContextPlanSnapshot.FromPlan(execution.Plan)
                });

                // ── PPT 流程：确定性管线 ────────────────────────
                if (isPptRequest)
                {
                    execution.Runtime.SetRolloutWriter(null);
                    // 用原始文本（非 effectiveText）提取文档引用
                    var textForPpt = attempt == 0 ? originalText : msg;

                    // 没有 feishu 文档 URL 时，取上一轮 AI 回复作为直接内容源
                    // 支持「上述内容整理成 PPT」「上面的整理一下」等上下文引用
                    string? directContent = null;
                    if (string.IsNullOrEmpty(ExtractFeishuDocId(textForPpt)))
                    {
                        var lastAssistantTurn = session.History.LastOrDefault(t => t.Role == "assistant");
                        if (lastAssistantTurn is { Content.Length: > 0 })
                        {
                            directContent = lastAssistantTurn.Content;
                            Console.WriteLine($"[PptOrchestrator] 无文档 URL，使用上一轮 AI 回复 ({directContent.Length} 字) 作为内容源");
                        }
                    }

                    var pptResult = await pptOrchestrator.RunAsync(
                        session, textForPpt, documentId: null, rolloutWriter, execution.Hooks, ct,
                        directContent: directContent);

                    return pptResult.Success
                        ? pptResult.Summary!
                        : $"PPT 生成失败: {pptResult.ErrorMessage}";
                }

                // ── 报告流程：确定性管线 ────────────────────────
                if (isReportFlow)
                {
                    execution.Runtime.SetRolloutWriter(null);
                    var reportResult = await reportOrchestrator.RunAsync(
                        session, msg, rolloutWriter, execution.Hooks, ct);

                    return reportResult.Success
                        ? reportResult.Summary
                        : $"报告生成部分完成: {reportResult.ErrorMessage}";
                }

                // ── 非报告非 PPT：原有自由 LLM 循环 ──────────────
                string result;
                try
                {
                    result = await execution.Runtime.RunAsync(session, msg, ct,
                        approvalCallback: (_, _, _) => new ValueTask<bool>(true));
                }
                finally
                {
                    execution.Runtime.SetRolloutWriter(null);
                }

                return result;
            }
            catch (Exception ex) when (attempt < maxAttempts)
            {
                var delay = TimeSpan.FromSeconds(Math.Pow(2, attempt + 1));
                Console.WriteLine($"[FeishuWebhook] retry in {(int)delay.TotalSeconds}s: {ex.Message}");
                await Task.Delay(delay, ct);
            }
        }
    }

    internal static bool IsContinueRequest(string text)
    {
        var t = text.Trim().ToLowerInvariant();
        return t is "继续" or "continue" or "继续啊" or "接着来" or "接着做" or "继续做"
            || t.StartsWith("继续", StringComparison.Ordinal) && t.Length <= 6;
    }

    private static string? ExtractFeishuDocId(string message)
    {
        var match = System.Text.RegularExpressions.Regex.Match(
            message, @"feishu\.cn/(?:docx|wiki)/([A-Za-z0-9]+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return match.Success ? match.Groups[1].Value : null;
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "...";
}
