using Microsoft.Extensions.AI;

namespace Yubo.AI.Claw;

/// <summary>
/// Organizer 模块共享的 LLM 调用工具 — 带指数退避重试。
/// </summary>
internal static class OrganizerLlmHelper
{
    private const int MaxRetries = 2;
    private static readonly TimeSpan[] RetryDelays = [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4)];

    /// <summary>
    /// 带重试的 LLM 调用。返回响应文本，全部失败返回 null。
    /// </summary>
    public static async Task<string?> CallWithRetryAsync(
        IChatClient chatClient,
        List<ChatMessage> messages,
        string label,
        CancellationToken ct)
    {
        for (var attempt = 0; attempt <= MaxRetries; attempt++)
        {
            try
            {
                var response = await chatClient.GetResponseAsync(messages, cancellationToken: ct);
                var text = response.Messages.FirstOrDefault()?.Text;
                if (!string.IsNullOrWhiteSpace(text))
                    return text;

                Console.WriteLine($"[SleepOrganizer] {label}: LLM返回空响应 (尝试 {attempt + 1}/{MaxRetries + 1})");
            }
            catch (Exception ex) when (attempt < MaxRetries && !ct.IsCancellationRequested)
            {
                Console.WriteLine($"[SleepOrganizer] {label}: LLM调用失败 (尝试 {attempt + 1}/{MaxRetries + 1}): {ex.Message}");
                await Task.Delay(RetryDelays[attempt], ct);
            }
        }

        return null;
    }
}
