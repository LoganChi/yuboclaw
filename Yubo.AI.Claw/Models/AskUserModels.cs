namespace Yubo.AI.Claw;

/// <summary>
/// ask_user 工具的选项定义。对齐 Codex 的 RequestUserInputQuestionOption。
/// </summary>
public sealed class AskUserQuestionOption
{
    public string Label { get; init; } = "";
    public string Description { get; init; } = "";
}

/// <summary>
/// ask_user 工具的单个问题。对齐 Codex 的 RequestUserInputQuestion。
/// </summary>
public sealed class AskUserQuestion
{
    /// <summary>问题标识，用于映射回答。</summary>
    public string Id { get; init; } = "";

    /// <summary>简短头部标签（12 字符以内）。</summary>
    public string Header { get; init; } = "";

    /// <summary>向用户提出的问题。</summary>
    public string Question { get; init; } = "";

    /// <summary>选项列表。必须提供 2-4 个选项。</summary>
    public AskUserQuestionOption[] Options { get; init; } = [];
}

/// <summary>
/// ask_user 工具入参。
/// </summary>
public sealed class AskUserArgs
{
    public AskUserQuestion[] Questions { get; init; } = [];
}

/// <summary>
/// 单个问题的用户回答。
/// </summary>
public sealed class AskUserAnswer
{
    public string QuestionId { get; init; } = "";
    public string Answer { get; init; } = "";
}

/// <summary>
/// ask_user 工具返回给 LLM 的完整回答。
/// </summary>
public sealed class AskUserResponse
{
    public AskUserAnswer[] Answers { get; init; } = [];
}
