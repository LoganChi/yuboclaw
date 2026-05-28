namespace Yubo.AI.Claw;

public readonly record struct AgentStreamEvent
{
    public string Type { get; init; }
    public string? Text { get; init; }
    public string? ToolName { get; init; }
    public string? ResultStatus { get; init; }
    public string? Result { get; init; }

    public static AgentStreamEvent TextDelta(string text) => new() { Type = "text_delta", Text = text };
    public static AgentStreamEvent ToolStarted(string name) => new() { Type = "tool_started", ToolName = name };
    public static AgentStreamEvent ToolDelta(string name, string chunk) => new() { Type = "tool_delta", ToolName = name, Text = chunk };
    public static AgentStreamEvent ToolCompleted(string name, string resultStatus, string? result = null) => new() { Type = "tool_completed", ToolName = name, ResultStatus = resultStatus, Result = result };
    public static AgentStreamEvent ErrorOccurred(string message) => new() { Type = "error", Text = message };
    public static AgentStreamEvent Complete() => new() { Type = "complete" };
    public static AgentStreamEvent LimitReached(string reason) => new() { Type = "limit_reached", Text = reason };
    public static AgentStreamEvent GoalTurnCompleted(string goalState, int turnCount) => new() { Type = "goal_turn_completed", Text = goalState, ResultStatus = turnCount.ToString() };
    public static AgentStreamEvent CompactionCompleted(int tokensBefore, int tokensAfter) => new() { Type = "compaction_completed", Text = $"{tokensBefore}→{tokensAfter}" };
    public static AgentStreamEvent ProgressReport(string done, string status, string next) => new() { Type = "progress_report", Text = $"Done: {done}\nStatus: {status}\nNext: {next}" };

    /// <summary>
    /// AI 向用户提问事件（对齐 Codex 的 RequestUserInputEvent）。
    /// 前端收到此事件后渲染交互 UI，等待用户回答。
    /// </summary>
    public static AgentStreamEvent AskUserRequested(string callId, string questionSummary)
        => new() { Type = "ask_user", ToolName = callId, Text = questionSummary };
}
