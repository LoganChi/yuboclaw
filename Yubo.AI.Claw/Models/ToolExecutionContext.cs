namespace Yubo.AI.Claw;

/// <summary>
/// 工具执行上下文，携带 Session 和调用环境信息
/// </summary>
public sealed class ToolExecutionContext
{
    public required Session Session { get; init; }
    public required string ToolName { get; init; }
    public required string ArgumentsJson { get; init; }
}
