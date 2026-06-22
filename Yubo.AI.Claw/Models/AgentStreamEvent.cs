namespace Yubo.AI.Claw;

public readonly record struct AgentStreamEvent
{
    public string Type { get; init; }
    public string? Text { get; init; }
    public string? ToolName { get; init; }
    public string? ResultStatus { get; init; }
    public string? Result { get; init; }

    /// <summary>
    /// 关联的 Goal ID。仅在 Goal 模式（create_goal 成功之后、TurnEngine 执行期间）下发的事件上携带；
    /// 其他事件保持 null。前端据此把同一 Goal 的所有事件聚合到任务容器。
    /// </summary>
    public string? GoalId { get; init; }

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

    /// <summary>
    /// Goal 任务启动事件。create_goal 成功后、进入 TurnEngine 之前下发一次。
    /// 前端据此把后续所有事件聚合为"一次任务"，并把任务启动前 user 消息之后的 AI 输出回溯归入任务容器。
    /// </summary>
    public static AgentStreamEvent GoalStarted(string goalId, string description)
        => new() { Type = "goal_started", GoalId = goalId, Text = description };

    /// <summary>
    /// Goal 任务结束事件。仅在 Goal 真正结束（Complete/Blocked/BudgetLimited）时下发；
    /// 本轮 SSE 流结束但 Goal 仍 Active 时不发。Text 携带 GoalState 字符串。
    /// </summary>
    public static AgentStreamEvent GoalCompleted(string goalId, string goalState)
        => new() { Type = "goal_completed", GoalId = goalId, Text = goalState };
}
