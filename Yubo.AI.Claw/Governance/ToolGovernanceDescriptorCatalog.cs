namespace Yubo.AI.Claw;

/// <summary>
/// 工具治理描述符：声明一个工具的风险级别、是否为变更操作等。
/// </summary>
public sealed class ToolGovernanceDescriptor
{
    public required string ToolName { get; init; }
    public ToolRiskLevel RiskLevel { get; init; }
    public bool IsMutation { get; init; }
    public string Description { get; init; } = "";
}

/// <summary>
/// 治理描述符目录：存储和查询工具的风险分级声明。
/// 让治理系统有据可依，而不是硬编码。
/// </summary>
public sealed class ToolGovernanceDescriptorCatalog
{
    private readonly Dictionary<string, ToolGovernanceDescriptor> _descriptors = new();

    public void Register(ToolGovernanceDescriptor descriptor)
    {
        _descriptors[descriptor.ToolName] = descriptor;
    }

    public bool TryGet(string toolName, out ToolGovernanceDescriptor? descriptor)
    {
        return _descriptors.TryGetValue(toolName, out descriptor);
    }

    public IReadOnlyList<ToolGovernanceDescriptor> AllDescriptors =>
        _descriptors.Values.ToList().AsReadOnly();
}
