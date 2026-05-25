namespace Yubo.AI.Claw;

public delegate ValueTask<bool> ToolApprovalCallback(string toolName, string arguments, CancellationToken ct);

/// <summary>
/// 每次工具调用后检查是否继续执行。返回 false 表示应立即终止当前 Turn。
/// </summary>
public delegate ValueTask<bool> ToolGuardCallback(string toolName, string arguments, CancellationToken ct);

public interface IAgentRuntime
{
    CircuitState CircuitBreakerState { get; }

    Task<string> RunAsync(
        Session session,
        string userMessage,
        CancellationToken ct,
        ToolApprovalCallback? approvalCallback = null,
        string? systemPromptSuffix = null,
        int? maxIterations = null,
        ToolGuardCallback? toolGuard = null);

    IAsyncEnumerable<AgentStreamEvent> RunStreamingAsync(
        Session session,
        string userMessage,
        CancellationToken ct,
        ToolApprovalCallback? approvalCallback = null,
        string? systemPromptSuffix = null,
        int? maxIterations = null,
        ToolGuardCallback? toolGuard = null);
}
