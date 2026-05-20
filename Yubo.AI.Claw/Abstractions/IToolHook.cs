namespace Yubo.AI.Claw;

public interface IToolHook
{
    string Name { get; }
    ValueTask<bool> BeforeExecuteAsync(string toolName, string arguments, CancellationToken ct);
    ValueTask AfterExecuteAsync(string toolName, string arguments, string result, TimeSpan duration, bool failed, CancellationToken ct);
}
