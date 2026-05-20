namespace Yubo.AI.Claw;

/// <summary>
/// 异步审批服务：工具执行前创建审批请求，外部系统/用户异步响应。
/// 支持超时自动拒绝，基于 TaskCompletionSource 实现。
/// </summary>
public sealed class ToolApprovalService
{
    private readonly Dictionary<string, ApprovalRequest> _pending = new();
    private readonly object _lock = new();

    /// <summary>创建一个审批请求，返回请求 ID。</summary>
    public string CreateRequest(string toolName, string argumentsJson)
    {
        var requestId = Guid.NewGuid().ToString("N")[..8];
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        lock (_lock)
        {
            _pending[requestId] = new ApprovalRequest
            {
                RequestId = requestId,
                ToolName = toolName,
                ArgumentsJson = argumentsJson,
                CompletionSource = tcs
            };
        }

        return requestId;
    }

    /// <summary>外部系统响应审批结果。</summary>
    public void Respond(string requestId, bool approved)
    {
        ApprovalRequest? request;
        lock (_lock)
        {
            _pending.Remove(requestId, out request);
        }

        request?.CompletionSource.TrySetResult(approved);
    }

    /// <summary>等待审批结果，超时自动拒绝。</summary>
    public async Task<bool> WaitForApprovalAsync(string requestId, TimeSpan timeout)
    {
        ApprovalRequest? request;
        lock (_lock)
        {
            _pending.TryGetValue(requestId, out request);
        }

        if (request == null) return false;

        using var cts = new CancellationTokenSource(timeout);
        try
        {
            // 注册超时取消
            _ = cts.Token.Register(() => request.CompletionSource.TrySetResult(false));
            return await request.CompletionSource.Task;
        }
        finally
        {
            lock (_lock)
            {
                _pending.Remove(requestId);
            }
        }
    }

    /// <summary>获取当前等待中的审批请求数量。</summary>
    public int PendingCount
    {
        get
        {
            lock (_lock)
            {
                return _pending.Count;
            }
        }
    }

    private sealed class ApprovalRequest
    {
        public required string RequestId { get; init; }
        public required string ToolName { get; init; }
        public required string ArgumentsJson { get; init; }
        public required TaskCompletionSource<bool> CompletionSource { get; init; }
    }
}
