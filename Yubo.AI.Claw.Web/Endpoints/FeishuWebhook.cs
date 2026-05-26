using System.Collections.Concurrent;
using System.Text.Json;
using Yubo.AI.Claw;
using Yubo.AI.Claw.Web.Hooks;

namespace Yubo.AI.Claw.Web.Endpoints;

public static class FeishuWebhookEndpoints
{
    public static void MapFeishuWebhook(this WebApplication app,
        FeishuChannel feishuChannel,
        AgentRuntime runtime,
        SessionManager sessionManager,
        RolloutStore rolloutStore,
        ConcurrentDictionary<string, SemaphoreSlim> chatLocks,
        Func<string, string, CancellationToken, ValueTask>? onDocCreated)
    {
        app.MapPost("/api/feishu/webhook", async (HttpContext ctx) =>
        {
            using var reader = new StreamReader(ctx.Request.Body);
            var body = await reader.ReadToEndAsync(ctx.RequestAborted);
            Console.WriteLine($"[FeishuWebhook] 收到请求: {Truncate(body, 500)}");

            var result = await feishuChannel.HandleWebhookAsync(body, ctx.RequestAborted);
            Console.WriteLine($"[FeishuWebhook] 解析结果: Challenge={result.Challenge}, IsMessage={result.IsMessageEvent}, IsBot={result.IsBotEvent}, ChatId={result.ChatId}, Text={result.Text}");

            // Challenge URL 验证
            if (result.Challenge is not null)
            {
                ctx.Response.ContentType = "application/json";
                await ctx.Response.WriteAsync($"{{\"challenge\":\"{result.Challenge}\"}}", ctx.RequestAborted);
                return;
            }

            // 非消息事件或 bot 消息，忽略
            if (!result.IsMessageEvent || result.IsBotEvent || string.IsNullOrWhiteSpace(result.Text))
                return;

            // 异步处理 AI 回复（飞书要求 3 秒内返回 200）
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

                    // 注入 RolloutWriter 记录事件日志
                    rolloutWriter = rolloutStore.GetOrCreateWriter(session.Id);
                    runtime.SetRolloutWriter(rolloutWriter);

                    Console.WriteLine($"[FeishuWebhook] 开始处理: ChatId={chatId}, Text={text}");

                    // 设置文档创建即时通知：当 create_doc 成功时，立即发飞书消息通知用户
                    var earlyNotified = false;
                    if (onDocCreated is not null && feishuChannel is not null)
                    {
                        var localChatId = chatId;
                        var localOnDocCreated = onDocCreated;
                        onDocCreated = async (docId, docTitle, ct) =>
                        {
                            var docUrl = $"https://www.feishu.cn/docx/{docId}";
                            var notifyMsg = $"文档已创建，正在生成配图...\n[{docTitle}]({docUrl})";
                            await feishuChannel.SendAsync(localChatId, notifyMsg, ct);
                            earlyNotified = true;
                            Console.WriteLine($"[FeishuWebhook] 提前通知已发送: ChatId={localChatId}, DocId={docId}");
                        };
                    }

                    // 续传检测
                    var effectiveText = text;
                    if (IsContinueRequest(text))
                    {
                        effectiveText = "用户要求继续。之前的报告生成流程因超时被中断。请查看已完成的步骤结果，从中断处继续完成报告（创建文档+插入已有的图片）。不要重新搜索或生成已完成的图片。";
                        Console.WriteLine($"[FeishuWebhook] 检测到续传请求，注入续传提示");
                    }

                    var reply = await RunWithAutoContinueAsync(runtime, session, effectiveText);

                    // 处理完成后持久化 Session
                    await sessionManager.SaveAsync(session, CancellationToken.None);

                    // 中断处理
                    if (reply.Contains("repetition_detected") || reply.Contains("max iterations exceeded"))
                    {
                        var continueHint = "报告生成过程中断。回复「继续」可从中断处恢复。";
                        Console.WriteLine($"[FeishuWebhook] 流程中断，保存上下文: {Truncate(reply, 200)}");
                        await feishuChannel.SendAsync(chatId, continueHint, CancellationToken.None);
                        return;
                    }

                    Console.WriteLine($"[FeishuWebhook] AI 回复: ChatId={chatId}, Reply={Truncate(reply, 200)}");

                    // 如果提前通知过，最终回复改为简短确认
                    if (earlyNotified)
                    {
                        await feishuChannel.SendAsync(chatId, "报告配图已全部插入完成。", CancellationToken.None);
                        Console.WriteLine($"[FeishuWebhook] 发送最终确认: ChatId={chatId}");
                    }
                    else
                    {
                        await feishuChannel.SendAsync(chatId, reply, CancellationToken.None);
                        Console.WriteLine($"[FeishuWebhook] 发送成功: ChatId={chatId}");
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[FeishuWebhook] AI 处理异常: ChatId={chatId}, Error={ex}");
                    await feishuChannel.SendAsync(chatId, "处理出错，回复「继续」可重试。", CancellationToken.None);
                }
                finally
                {
                    if (rolloutWriter is not null)
                        await rolloutWriter.FlushAsync();
                    runtime.SetRolloutWriter(null);
                    sem.Release();
                }
            }, CancellationToken.None);
        });
    }

    /// <summary>执行 RunAsync，失败时自动续期</summary>
    private static async Task<string> RunWithAutoContinueAsync(AgentRuntime runtime, Session session, string userText)
    {
        const int maxAttempts = 3;
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                var msg = attempt == 0
                    ? userText
                    : "之前的操作因网络问题中断了，请继续完成未完成的工作。不要重复已完成的部分，从中断处继续。";
                return await runtime.RunAsync(session, msg, CancellationToken.None,
                    approvalCallback: (_, _, _) => new ValueTask<bool>(true));
            }
            catch (Exception ex) when (attempt < maxAttempts)
            {
                var delay = TimeSpan.FromSeconds(Math.Pow(2, attempt + 1));
                Console.WriteLine(
                    $"[FeishuWebhook] 第 {attempt + 1} 次处理失败，{(int)delay.TotalSeconds}s 后自动续期: {ex.Message}");
                await Task.Delay(delay);
            }
        }
    }

    internal static bool IsContinueRequest(string text)
    {
        var t = text.Trim().ToLowerInvariant();
        return t is "继续" or "continue" or "继续吧" or "接着来" or "接着做" or "继续做"
            || t.StartsWith("继续") && t.Length <= 6;
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "...";
}
