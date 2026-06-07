using Microsoft.Extensions.AI;

namespace Yubo.AI.Claw;

/// <summary>
/// 跨会话知识整合器 — 汇总所有 Session 摘要，提取用户画像和项目主题。
/// </summary>
public sealed class KnowledgeIntegrator
{
    private const string SummaryPrefix = "organizer:session-summary:";
    private const string DigestKey = "organizer:knowledge-digest";

    private static readonly string SystemPrompt = """
        你是一个知识整合助手。以下是多个AI对话的结构化摘要。
        请你分析这些摘要，生成一份跨会话的知识整合报告。

        **输出格式**（Markdown）：

        ## 用户画像
        提炼用户的技术背景、偏好、常用工具、沟通风格。
        - 技术栈：...
        - 常用工具：...
        - 工作模式：...
        - 特殊偏好/约束：...

        ## 活跃项目/主题
        按主题归类，列出涉及的项目或关注领域。
        ### {项目/主题名}
        - 涉及会话数：N
        - 核心进展：...
        - 待解决的问题：...

        ## 全局待办事项
        汇总所有会话中尚未完成的TODO，去重后按优先级排列。
        - [ ] [任务]（来源：会话标题）

        ## 重要知识沉淀
        从多个会话中提炼的、值得长期保留的知识或经验教训。

        **注意**：
        - 基于事实整合，不要编造内容
        - 如果摘要数量少于2个，返回空内容
        """;

    private readonly IChatClient _chatClient;
    private readonly IMemoryStore _memoryStore;

    public KnowledgeIntegrator(IChatClient chatClient, IMemoryStore memoryStore)
    {
        _chatClient = chatClient;
        _memoryStore = memoryStore;
    }

    /// <summary>
    /// 汇总所有已有摘要，生成跨会话知识整合报告。
    /// </summary>
    public async Task<bool> IntegrateAsync(CancellationToken ct)
    {
        // 1. 批量加载所有摘要（单次查询）
        var summaries = await _memoryStore.LoadNotesWithPrefixAsync(SummaryPrefix, ct);
        if (summaries.Count < 2)
        {
            Console.WriteLine($"[SleepOrganizer] 摘要数量不足({summaries.Count})，跳过知识整合");
            return false;
        }

        // 2. 构造 LLM 请求
        var summariesText = string.Join("\n\n---\n\n",
            summaries.Select((s, i) => $"### 摘要 {i + 1}\n{s.Content}"));

        var messages = new List<ChatMessage>
        {
            new(ChatRole.System, SystemPrompt),
            new(ChatRole.User, $"""
                共 {summaries.Count} 个会话摘要，请整合分析：

                {summariesText}
                """)
        };

        // 3. 调用 LLM（含重试）
        try
        {
            var digest = await CallLlmWithRetryAsync(messages, ct);

            if (string.IsNullOrWhiteSpace(digest))
                return false;

            // 4. 保存知识摘要
            var sessionIds = summaries
                .Select(s =>
                {
                    var lastColon = s.Key.LastIndexOf(':');
                    var id = lastColon >= 0 && lastColon < s.Key.Length - 1
                        ? s.Key[(lastColon + 1)..]
                        : s.Key;
                    return id.Length > 8 ? id[..8] + "..." : id;
                });

            var enriched = $"""
                # 知识整合摘要

                > 生成时间: {DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm}
                > 整合会话数: {summaries.Count}
                > 涵盖会话: {string.Join(", ", sessionIds)}

                ---

                {digest}
                """;

            await _memoryStore.SaveNoteAsync(DigestKey, enriched, ct);
            Console.WriteLine($"[SleepOrganizer] 知识整合已更新，涵盖 {summaries.Count} 个会话");
            return true;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[SleepOrganizer] 知识整合失败: {ex.Message}");
            return false;
        }
    }

    private async Task<string?> CallLlmWithRetryAsync(
        List<ChatMessage> messages, CancellationToken ct)
    {
        return await OrganizerLlmHelper.CallWithRetryAsync(
            _chatClient, messages, "知识整合", ct);
    }
}
