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
        Func<string, string, CancellationToken, ValueTask>? onDocCreated)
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
                        session,
                        effectiveText,
                        rolloutWriter,
                        hooks =>
                        {
                            var progressHook = hooks.OfType<ConsoleProgressHook>().FirstOrDefault();
                            if (progressHook is null || onDocCreated is null)
                                return;

                            progressHook.OnDocCreated = async (docId, docTitle, ct) =>
                            {
                                var docUrl = $"https://www.feishu.cn/docx/{docId}";
                                var notifyMsg = $"文档已创建，正在生成配图...\n[{docTitle}]({docUrl})";
                                await feishuChannel.SendAsync(chatId, notifyMsg, ct);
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
        Session session,
        string userText,
        RolloutWriter? rolloutWriter,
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

                rolloutWriter?.Enqueue(new TurnContextItem
                {
                    TurnNumber = 0,
                    TotalInputTokens = session.TotalInputTokens,
                    TotalOutputTokens = session.TotalOutputTokens,
                    ContextTokens = session.LastKnownContextTokens,
                    Plan = TurnContextPlanSnapshot.FromPlan(execution.Plan)
                });

                string result;
                try
                {
                    result = await execution.Runtime.RunAsync(session, msg, CancellationToken.None,
                        approvalCallback: (_, _, _) => new ValueTask<bool>(true));
                }
                finally
                {
                    execution.Runtime.SetRolloutWriter(null);
                }

                // 报告流程完整性守护：如果 report-flow 被激活但结果中没有文档链接，
                // 说明 AI 中途返回了纯文本而没有创建文档。自动注入继续指令。
                if (isReportFlow && attempt < maxAttempts
                    && !result.Contains("feishu.cn/docx/", StringComparison.OrdinalIgnoreCase)
                    && !result.Contains("feishu.cn/doc/", StringComparison.OrdinalIgnoreCase))
                {
                    Console.WriteLine("[FeishuWebhook] 报告流程未产出文档链接，自动注入继续指令");
                    msg = "你还没有创建飞书文档。按照报告流程，你必须立即调用 feishu_cli create_doc 创建文档，然后调用 image_gen 生成配图，最后用 insert_media 插入。不要返回纯文本摘要。";
                    continue;
                }

                return result;
            }
            catch (Exception ex) when (attempt < maxAttempts)
            {
                var delay = TimeSpan.FromSeconds(Math.Pow(2, attempt + 1));
                Console.WriteLine($"[FeishuWebhook] retry in {(int)delay.TotalSeconds}s: {ex.Message}");
                await Task.Delay(delay);
            }
        }
    }

    internal static bool IsContinueRequest(string text)
    {
        var t = text.Trim().ToLowerInvariant();
        return t is "继续" or "continue" or "继续啊" or "接着来" or "接着做" or "继续做"
            || t.StartsWith("继续", StringComparison.Ordinal) && t.Length <= 6;
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "...";
}
