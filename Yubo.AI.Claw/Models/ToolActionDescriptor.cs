namespace Yubo.AI.Claw;

/// <summary>
/// 工具动作描述符，用于治理系统判断工具行为
/// </summary>
public sealed class ToolActionDescriptor
{
    public bool IsMutation { get; init; }
    public bool RequiresApproval { get; init; }
    public string? Summary { get; init; }
}

/// <summary>
/// 工具动作描述符提供者。工具实现此接口可声明自己的行为特征。
/// </summary>
public interface IToolActionDescriptorProvider
{
    ToolActionDescriptor ResolveActionDescriptor(string argumentsJson);
}
