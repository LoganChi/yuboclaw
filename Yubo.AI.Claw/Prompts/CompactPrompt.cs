namespace Yubo.AI.Claw;

/// <summary>
/// 上下文压缩 Prompt 模板。与 ContinuationPrompt / BudgetLimitPrompt 风格一致。
/// </summary>
public static class CompactPrompt
{
    /// <summary>
    /// 生成压缩指令 prompt，指导 LLM 对历史对话生成工作交接摘要。
    /// </summary>
    public static string RenderCompactPrompt()
    {
        return """
            你正在执行上下文压缩（Context Compaction）。请为另一个 AI 助手生成工作交接摘要。

            请包含：
            - 当前进度和关键决策
            - 重要的上下文、约束条件或用户偏好
            - 剩余待办事项（明确的下一步）
            - 继续工作所需的任何关键数据、示例或参考信息

            要求：
            - 简洁、结构化
            - 使用 Markdown 格式
            - 专注于帮助下一个 AI 无缝继续工作，避免重复已完成的工作
            - 不要包含工具调用的原始 JSON，只保留关键结论
            """;
    }

    /// <summary>
    /// 生成摘要前缀，作为压缩后注入的历史消息的前缀说明。
    /// </summary>
    public static string RenderSummaryPrefix()
    {
        return "[上下文摘要] 另一个 AI 助手执行了前序工作并生成了以下摘要。" +
               "请基于此摘要继续工作，避免重复已完成的工作：\n\n";
    }
}
