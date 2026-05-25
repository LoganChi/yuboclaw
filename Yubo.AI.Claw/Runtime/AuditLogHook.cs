namespace Yubo.AI.Claw;

/// <summary>
/// IToolHook 实现：自动将每次工具调用记入 ToolAuditLog。
/// </summary>
public sealed class AuditLogHook : IToolHook
{
    private readonly ToolAuditLog _auditLog;

    public AuditLogHook(ToolAuditLog auditLog)
    {
        _auditLog = auditLog;
    }

    public string Name => "audit_log";

    public ValueTask<HookResult> BeforeExecuteAsync(string toolName, string arguments, CancellationToken ct)
    {
        return new(HookResult.Allow());
    }

    public ValueTask AfterExecuteAsync(
        string toolName,
        string arguments,
        string result,
        TimeSpan duration,
        bool failed,
        CancellationToken ct)
    {
        _auditLog.Record(new ToolAuditEntry
        {
            ToolName = toolName,
            Arguments = arguments,
            Result = result,
            Duration = duration,
            Failed = failed
        });

        return ValueTask.CompletedTask;
    }
}
