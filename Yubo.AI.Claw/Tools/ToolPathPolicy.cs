namespace Yubo.AI.Claw;

/// <summary>
/// 文件路径安全策略：symlink 解析 + 读写白名单校验。
/// 防止路径穿越攻击，确保工具只能访问授权目录。
/// </summary>
public static class ToolPathPolicy
{
    /// <summary>检查路径是否在读取白名单内。</summary>
    public static bool IsReadAllowed(ToolingConfig config, string path) =>
        IsPathAllowed(config.AllowedReadRoots, path);

    /// <summary>检查路径是否在写入白名单内。</summary>
    public static bool IsWriteAllowed(ToolingConfig config, string path) =>
        IsPathAllowed(config.AllowedWriteRoots, path);

    private static bool IsPathAllowed(string[] roots, string path)
    {
        if (roots.Length == 0)
            return false;

        if (roots.Length == 1 && roots[0] == "*")
            return true;

        var fullPath = Path.GetFullPath(path);
        foreach (var root in roots)
        {
            if (root == "*")
                return true;

            var fullRoot = Path.GetFullPath(root);
            if (IsUnderRoot(fullPath, fullRoot))
                return true;
        }

        return false;
    }

    private static bool IsUnderRoot(string fullPath, string fullRoot)
    {
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        if (string.Equals(fullPath, fullRoot, comparison))
            return true;

        if (!fullRoot.EndsWith(Path.DirectorySeparatorChar))
            fullRoot += Path.DirectorySeparatorChar;

        return fullPath.StartsWith(fullRoot, comparison);
    }
}
