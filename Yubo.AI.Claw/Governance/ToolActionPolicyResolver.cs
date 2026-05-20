namespace Yubo.AI.Claw;

/// <summary>
/// 动作策略解析器：根据工具的治理描述符自动决定治理动作。
/// 策略规则：
///   - Critical/High 风险 → Block
///   - Medium 风险 + IsMutation → RequireApproval
///   - Low 风险 + 只读 → Allow
///   - 未注册的工具 → Allow（默认信任）
/// </summary>
public sealed class ToolActionPolicyResolver
{
    private readonly ToolGovernanceDescriptorCatalog _catalog;

    public ToolActionPolicyResolver(ToolGovernanceDescriptorCatalog catalog)
    {
        _catalog = catalog;
    }

    public GovernanceDecision Resolve(string toolName, string argumentsJson)
    {
        if (!_catalog.TryGet(toolName, out var descriptor) || descriptor == null)
        {
            return new GovernanceDecision
            {
                Action = GovernanceAction.Allow,
                Reason = "Tool not registered in catalog; allowed by default."
            };
        }

        // Critical 和 High 风险一律阻止
        if (descriptor.RiskLevel is ToolRiskLevel.Critical or ToolRiskLevel.High)
        {
            return new GovernanceDecision
            {
                Action = GovernanceAction.Block,
                Reason = $"Tool '{toolName}' is {descriptor.RiskLevel} risk: {descriptor.Description}"
            };
        }

        // Medium 风险 + 变更操作需要审批
        if (descriptor.RiskLevel == ToolRiskLevel.Medium && descriptor.IsMutation)
        {
            return new GovernanceDecision
            {
                Action = GovernanceAction.RequireApproval,
                Reason = $"Tool '{toolName}' is a medium-risk mutation operation: {descriptor.Description}"
            };
        }

        // Low 风险或 Medium 只读 → 放行
        return new GovernanceDecision
        {
            Action = GovernanceAction.Allow,
            Reason = $"Tool '{toolName}' is {descriptor.RiskLevel} risk, allowed."
        };
    }
}
