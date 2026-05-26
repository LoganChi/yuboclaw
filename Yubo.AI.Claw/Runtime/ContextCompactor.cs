using Microsoft.Extensions.AI;

namespace Yubo.AI.Claw;

/// <summary>
/// 上下文压缩结果。
/// </summary>
public sealed class CompactionResult
{
    public bool Success { get; init; }
    public int TokensBefore { get; init; }
    public int TokensAfter { get; init; }
    public string? Summary { get; init; }
    public string? ErrorMessage { get; init; }

    /// <summary>压缩产生的 RolloutItem（包含 replacement_history），用于写入事件日志。</summary>
    public CompactedRolloutItem? RolloutItem { get; init; }

    public static CompactionResult Failed(string error, int tokensBefore) => new()
    {
        Success = false,
        TokensBefore = tokensBefore,
        ErrorMessage = error
    };
}

/// <summary>
/// 上下文压缩器。让 LLM 对历史对话生成摘要，然后用摘要 + 保留的关键消息替换完整历史。
/// 设计参考 Codex 的 Memento 策略。
/// </summary>
public sealed class ContextCompactor
{
    private readonly IChatClient _chatClient;
    private readonly CompactionPolicy _policy;

    public ContextCompactor(IChatClient chatClient, CompactionPolicy policy)
    {
        _chatClient = chatClient;
        _policy = policy;
    }

    /// <summary>
    /// 执行上下文压缩。流程：
    /// 1. 保存旧历史快照为 replacement_history
    /// 2. 构造压缩 prompt + 全部历史 → LLM 生成摘要
    /// 3. 提取用户消息，按 token 预算倒序保留最近的
    /// 4. 构建新历史：摘要(user) + 保留的用户消息
    /// 5. 替换 session 历史
    /// </summary>
    public async Task<CompactionResult> CompactAsync(
        Session session,
        CancellationToken ct,
        Goal? goal = null,
        CompactionTrigger trigger = CompactionTrigger.MidTurn,
        RolloutWriter? rolloutWriter = null)
    {
        var tokensBefore = session.LastKnownContextTokens;
        var history = session.History;

        if (history.Count == 0)
        {
            return CompactionResult.Failed("历史为空，无需压缩", tokensBefore);
        }

        // 1. 保存旧历史快照（replacement_history）
        var replacementHistory = history.Select(t => new MessageItem
        {
            Role = t.Role,
            Content = t.Content
        }).ToList();

        // 2. 构造压缩 prompt + 历史，调用 LLM 生成摘要
        var summary = await GenerateSummaryAsync(history, goal, ct);
        if (summary == null)
        {
            return CompactionResult.Failed("摘要生成失败", tokensBefore);
        }

        // 3. 收集用户消息，按 token 预算倒序保留
        var retainedUserMessages = RetainUserMessages(session.GetUserMessages(), _policy.UserMessageBudgetTokens);

        // 4. 构建压缩后的新历史
        var newHistory = new List<ChatTurn>();
        var prefix = CompactPrompt.RenderSummaryPrefix();
        if (goal != null)
        {
            prefix += $"\n\n<goal_context>\n目标: {goal.Description}\n状态: {goal.State}\n" +
                      $"进度: {goal.Summary ?? "无"}\nTurn: {goal.Budget.TurnCount}\n" +
                      $"请务必保留此目标信息并继续执行。\n</goal_context>\n\n";
        }
        newHistory.Add(ChatTurn.User(prefix + summary));
        newHistory.AddRange(retainedUserMessages);

        // 5. 替换历史
        session.ReplaceHistory(newHistory);
        // 压缩后重置活跃 token，下次 LLM 调用会重新获取真实值
        session.UpdateContextTokens(0);

        // 6. 构建 CompactedRolloutItem（包含 replacement_history）
        var compactedItem = new CompactedRolloutItem
        {
            Summary = summary,
            ReplacementHistory = replacementHistory,
            TokensBefore = tokensBefore,
            Trigger = trigger.ToString()
        };

        // 7. 写入 rollout 事件日志
        rolloutWriter?.Enqueue(compactedItem);

        return new CompactionResult
        {
            Success = true,
            TokensBefore = tokensBefore,
            Summary = summary,
            RolloutItem = compactedItem
        };
    }

    /// <summary>
    /// 调用 LLM 生成历史摘要。带重试。
    /// </summary>
    private async Task<string?> GenerateSummaryAsync(IReadOnlyList<ChatTurn> history, Goal? goal, CancellationToken ct)
    {
        for (var attempt = 0; attempt <= _policy.MaxRetries; attempt++)
        {
            try
            {
                var messages = BuildCompactMessages(history, goal);
                var response = await _chatClient.GetResponseAsync(messages, cancellationToken: ct);
                var summary = response.Messages.FirstOrDefault()?.Text;
                if (!string.IsNullOrWhiteSpace(summary))
                {
                    return summary;
                }
            }
            catch (Exception ex) when (attempt < _policy.MaxRetries)
            {
                var delay = TimeSpan.FromSeconds(Math.Pow(2, attempt))
                          + TimeSpan.FromMilliseconds(Random.Shared.Next(0, 500));
                Console.WriteLine(
                    $"[ContextCompactor] 摘要生成失败 ({attempt + 1}/{_policy.MaxRetries + 1}), " +
                    $"{(int)delay.TotalSeconds}s 后重试: {ex.Message}");
                await Task.Delay(delay, ct);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
        }

        return null;
    }

    /// <summary>
    /// 构造用于生成摘要的消息列表。如果有活跃 Goal，注入目标上下文。
    /// </summary>
    private static List<ChatMessage> BuildCompactMessages(IReadOnlyList<ChatTurn> history, Goal? goal)
    {
        var messages = new List<ChatMessage>();

        // 压缩指令作为 system prompt
        messages.Add(new ChatMessage(ChatRole.System, CompactPrompt.RenderCompactPrompt()));

        // 如果有活跃 Goal，注入目标上下文（确保压缩后目标不丢失）
        if (goal != null)
        {
            messages.Add(new ChatMessage(ChatRole.User,
                $"<goal_context>\n当前目标: {goal.Description}\n状态: {goal.State}\n" +
                $"进度: {goal.Summary ?? "无"}\nTurn: {goal.Budget.TurnCount}\n" +
                $"请在摘要中务必保留此目标信息，确保下一个 AI 无缝继续执行。\n</goal_context>"));
        }

        // 完整历史
        foreach (var turn in history)
        {
            var role = turn.Role switch
            {
                "user" => ChatRole.User,
                "assistant" => ChatRole.Assistant,
                "system" => ChatRole.System,
                _ => ChatRole.User
            };
            messages.Add(new ChatMessage(role, turn.Content));
        }

        return messages;
    }

    /// <summary>
    /// 按 token 预算保留最近的用户消息。倒序选取，预算用完为止。
    /// 粗略估算：1 个中文字符 ≈ 2 token，1 个英文单词 ≈ 1.3 token。
    /// 这里用字符数/2 作为简单估算，确保不超出预算。
    /// </summary>
    private static List<ChatTurn> RetainUserMessages(IReadOnlyList<ChatTurn> userMessages, int tokenBudget)
    {
        if (userMessages.Count == 0) return [];

        // 粗略 token 估算：字符数 / 2
        var retained = new List<ChatTurn>();
        var remainingBudget = tokenBudget;

        // 从最新消息开始，倒序遍历
        for (var i = userMessages.Count - 1; i >= 0; i--)
        {
            var msg = userMessages[i];
            var estimatedTokens = Math.Max(1, msg.Content.Length / 2);

            if (estimatedTokens <= remainingBudget)
            {
                retained.Add(msg);
                remainingBudget -= estimatedTokens;
            }
            else
            {
                // 超出预算，停止
                break;
            }
        }

        // 反转回正序（按时间先后）
        retained.Reverse();
        return retained;
    }
}
