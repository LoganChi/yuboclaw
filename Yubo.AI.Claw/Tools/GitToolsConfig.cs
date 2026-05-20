namespace Yubo.AI.Claw;

/// <summary>
/// Git 工具配置：控制破坏性操作和输出限制。
/// </summary>
public sealed class GitToolsConfig
{
    public bool AllowPush { get; init; }
    public int MaxDiffBytes { get; init; } = 64 * 1024;
}
