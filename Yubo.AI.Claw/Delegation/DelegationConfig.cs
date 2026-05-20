namespace Yubo.AI.Claw;

/// <summary>
/// 委派配置：控制最大委派深度，防止无限递归。
/// </summary>
public sealed class DelegationConfig
{
    public int MaxDepth { get; init; } = 2;
}
