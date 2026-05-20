namespace Yubo.AI.Claw;

/// <summary>
/// 工具的流式变体：执行结果通过 IAsyncEnumerable 逐块推送，
/// 而非等全部完成后才返回。适用于长时间运行的工具（web_fetch、code_exec 等）。
/// </summary>
public interface IStreamingTool : ITool
{
    IAsyncEnumerable<string> ExecuteStreamingAsync(string argumentsJson, CancellationToken ct);
}
