namespace Yubo.AI.Claw;

public enum GovernanceAction
{
    Allow,
    Block,
    RequireApproval
}

public enum ToolRiskLevel
{
    Low,
    Medium,
    High,
    Critical
}

public sealed class GovernanceDecision
{
    public GovernanceAction Action { get; init; }
    public string Reason { get; init; } = "";
    public double TrustScore { get; init; }
    public string? PolicyId { get; init; }
}

public sealed class ToolGovernanceContext
{
    public string ToolName { get; init; } = "";
    public string Arguments { get; init; } = "";
    public ToolRiskLevel RiskLevel { get; init; }
    public Session Session { get; init; } = null!;
}

public sealed class ToolGovernanceExecutionResult
{
    public bool Succeeded { get; init; }
    public string? Result { get; init; }
    public string? FailureCode { get; init; }
    public string? FailureMessage { get; init; }
    public TimeSpan Duration { get; init; }
}

public interface IToolGovernanceService
{
    ValueTask<GovernanceDecision> AuthorizeAsync(ToolGovernanceContext context, CancellationToken ct);
    ValueTask RecordResultAsync(ToolGovernanceContext context, GovernanceDecision decision,
        ToolGovernanceExecutionResult result, CancellationToken ct);
}
