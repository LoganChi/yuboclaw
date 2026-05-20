namespace Yubo.AI.Claw;

/// <summary>
/// 带上下文的工具接口。工具实现此接口可获得 Session 等上下文信息。
/// 同时也必须实现 ITool（基础 ExecuteAsync 不会被调用）。
/// </summary>
public interface IToolWithContext : ITool
{
    ValueTask<string> ExecuteAsync(string argumentsJson, ToolExecutionContext context, CancellationToken ct);
}
