namespace Yubo.AI.Claw;

/// <summary>
/// Hook 执行结果。支持允许、拒绝和输入重写。
/// </summary>
public readonly record struct HookResult
{
    public bool Allowed { get; init; }
    public string? ModifiedArguments { get; init; }

    /// <summary>允许执行，不修改参数。</summary>
    public static HookResult Allow() => new() { Allowed = true };

    /// <summary>阻止执行。</summary>
    public static HookResult Deny() => new() { Allowed = false };

    /// <summary>允许执行，但重写工具参数。</summary>
    public static HookResult Rewrite(string newArguments) => new() { Allowed = true, ModifiedArguments = newArguments };
}

public interface IToolHook
{
    string Name { get; }
    ValueTask<HookResult> BeforeExecuteAsync(string toolName, string arguments, CancellationToken ct);
    ValueTask AfterExecuteAsync(string toolName, string arguments, string result, TimeSpan duration, bool failed, CancellationToken ct);
}
