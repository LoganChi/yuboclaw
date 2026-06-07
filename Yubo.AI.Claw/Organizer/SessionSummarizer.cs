using Microsoft.Extensions.AI;

namespace Yubo.AI.Claw;

/// <summary>
/// 会话摘要生成器 — 将 Session 对话历史提炼为结构化摘要，保存为 Memory Note。
/// </summary>
public sealed class SessionSummarizer
{
    private const string NoteKeyPrefix = "organizer:session-summary:";

    private static readonly string SystemPrompt = """
        你是一个智能会话整理助手。请分析以下AI对话历史，生成结构化摘要。

        **要求**：
        1. **关键决策**：列出达成的结论、做出的选择、确定的技术方案
        2. **待办事项**：提取TODO项（明确的下一步行动），按优先级排序
        3. **用户偏好**：识别用户的技术偏好、风格偏好、约束条件
        4. **重要上下文**：保留关键的背景信息、参考链接、代码片段

        **输出格式**（Markdown）：

        ## 关键决策
        - [决策1]
        - [决策2]

        ## 待办事项（TODO）
        - [ ] [任务1]（优先级：高）
        - [ ] [任务2]（优先级：中）

        ## 用户偏好
        - 编程语言：XXX
        - 工具偏好：XXX
        - 其他约束：XXX

        ## 重要上下文
        - [背景信息1]
        - [背景信息2]

        **注意**：
        - 不要重复对话内容，只提取价值信息
        - TODO项必须可执行（明确的行动步骤）
        - 如果对话内容过于简短或无实质内容，返回空摘要即可
        """;

    private readonly IChatClient _chatClient;
    private readonly IMemoryStore _memoryStore;

    public SessionSummarizer(IChatClient chatClient, IMemoryStore memoryStore)
    {
        _chatClient = chatClient;
        _memoryStore = memoryStore;
    }

    /// <summary>
    /// 生成 Session 摘要并保存为 Memory Note。已摘要的会话会跳过。
    /// </summary>
    public async Task<bool> SummarizeAsync(
        Session session, int minTurns, CancellationToken ct)
    {
        // 1. 检查对话轮数
        var userMessages = session.GetUserMessages();
        if (userMessages.Count < minTurns)
        {
            Console.WriteLine($"[SleepOrganizer] 跳过短会话 {session.Id} ({userMessages.Count}轮)");
            return false;
        }

        // 2. 去重/过时检查
        var noteKey = $"{NoteKeyPrefix}{session.Id}";
        var existing = await _memoryStore.LoadNoteAsync(noteKey, ct);
        if (existing is not null)
        {
            // 检查摘要是否过时：提取摘要中记录的 history 版本号
            var versionMatch = System.Text.RegularExpressions.Regex.Match(
                existing, @"history-version:(\d+)");
            if (versionMatch.Success &&
                int.TryParse(versionMatch.Groups[1].Value, out var version) &&
                version >= session.History.Count)
            {
                Console.WriteLine($"[SleepOrganizer] 已摘要且未过时，跳过 {session.Id}");
                return false;
            }

            Console.WriteLine($"[SleepOrganizer] 摘要已过时，重新生成 {session.Id}");
        }

        // 3. 构造 LLM 请求
        var historyText = FormatHistory(session.History);
        var messages = new List<ChatMessage>
        {
            new(ChatRole.System, SystemPrompt),
            new(ChatRole.User, $"""
                **会话信息**：
                - 会话ID: {session.Id}
                - 标题: {session.Title}
                - 总Token: {session.TotalInputTokens + session.TotalOutputTokens}

                **对话历史**：
                {historyText}
                """)
        };

        // 4. 调用 LLM（含重试）
        try
        {
            var summary = await OrganizerLlmHelper.CallWithRetryAsync(
                _chatClient, messages, $"摘要:{session.Id[..Math.Min(8, session.Id.Length)]}", ct);

            if (string.IsNullOrWhiteSpace(summary))
                return false;

            // 5. 保存摘要 Note
            var enriched = EnrichSummary(summary, session);
            await _memoryStore.SaveNoteAsync(noteKey, enriched, ct);

            Console.WriteLine($"[SleepOrganizer] 摘要已保存: {noteKey}");
            return true;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[SleepOrganizer] 摘要失败 {session.Id}: {ex.Message}");
            return false;
        }
    }

    private static string FormatHistory(IReadOnlyList<ChatTurn> history)
    {
        return string.Join("\n\n", history.Select(turn =>
            $"**{turn.Role}** ({turn.Timestamp:yyyy-MM-dd HH:mm}):\n{turn.Content}"));
    }

    private static string EnrichSummary(string summary, Session session)
    {
        var history = session.History;
        var duration = history.Count > 1
            ? (history.Last().Timestamp - history.First().Timestamp).TotalMinutes
            : 0;

        return $"""
            # 会话摘要: {session.Title}

            > SessionId: `{session.Id}` | 时长: {duration:F0}分钟 | Token: {session.TotalInputTokens + session.TotalOutputTokens}
            > history-version:{history.Count} | 活跃技能: {string.Join(", ", session.RecentActivatedSkills)}
            > 活跃工具: {string.Join(", ", session.RecentActivatedTools)}
            > 生成时间: {DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm}

            ---

            {summary}
            """;
    }
}
