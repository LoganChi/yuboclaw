namespace Yubo.AI.Claw;

/// <summary>
/// 工具全局配置。控制文件读写根目录白名单、是否允许 Shell 等。
/// </summary>
public sealed class ToolingConfig
{
    /// <summary>允许读取的根目录。空数组 = 全部拒绝。["*"] = 全部允许。</summary>
    public string[] AllowedReadRoots { get; init; } = ["*"];

    /// <summary>允许写入的根目录。空数组 = 全部拒绝。["*"] = 全部允许。</summary>
    public string[] AllowedWriteRoots { get; init; } = [];

    /// <summary>是否允许执行 Shell 命令。</summary>
    public bool AllowShell { get; init; }

    /// <summary>WebFetch 超时秒数。</summary>
    public int WebFetchTimeoutSeconds { get; init; } = 30;

    /// <summary>WebFetch 最大响应 KB。</summary>
    public int WebFetchMaxSizeKb { get; init; } = 512;

    /// <summary>Shell 命令默认超时秒数。</summary>
    public int ShellTimeoutSeconds { get; init; } = 30;
}
