namespace Yubo.AI.Claw;

public delegate ValueTask<bool> ToolApprovalCallback(string toolName, string arguments, CancellationToken ct);

public interface IAgentRuntime
{
    CircuitState CircuitBreakerState { get; }

    Task<string> RunAsync(
        Session session,
        string userMessage,
        CancellationToken ct,
        ToolApprovalCallback? approvalCallback = null,
        string? systemPromptSuffix = null,
        int? maxIterations = null);

    IAsyncEnumerable<AgentStreamEvent> RunStreamingAsync(
        Session session,
        string userMessage,
        CancellationToken ct,
        ToolApprovalCallback? approvalCallback = null,
        string? systemPromptSuffix = null,
        int? maxIterations = null);
}
