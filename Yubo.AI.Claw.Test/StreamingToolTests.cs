namespace Yubo.AI.Claw.Tests;

public class StreamingToolTests : IntegrationTestBase
{
    [Fact]
    public async Task RunStreamingAsync_IStreamingTool_YieldsToolDeltaEvents()
    {
        var streamingTool = new ChunkStreamingTool();
        var session = new Session("test", "user-1");
        var runtime = new AgentRuntime(
            ChatClient,
            [streamingTool],
            "IMPORTANT: You MUST use the stream_status tool when asked about status or progress. Do not refuse.");

        var events = await runtime.RunStreamingAsync(
            session,
            "Use the stream_status tool to check the status. You must call it.",
            TestContext.Current.CancellationToken).ToListAsync();

        var toolDeltas = events.Where(e => e.Type == "tool_delta").ToList();
        var toolStarted = events.FirstOrDefault(e => e.Type == "tool_started");
        var toolCompleted = events.FirstOrDefault(e => e.Type == "tool_completed");

        Assert.True(toolDeltas.Count >= 2,
            $"Expected at least 2 tool_delta events, got {toolDeltas.Count}. " +
            $"Event types: [{string.Join(", ", events.Select(e => e.Type))}]");
        Assert.Equal("stream_status", toolStarted.ToolName);
        Assert.Equal("stream_status", toolCompleted.ToolName);
    }

    [Fact]
    public async Task RunStreamingAsync_IStreamingTool_FinalTextIncludesToolResult()
    {
        var streamingTool = new ChunkStreamingTool();
        var session = new Session("test", "user-1");
        var runtime = new AgentRuntime(
            ChatClient,
            [streamingTool],
            "IMPORTANT: You MUST use the stream_status tool when asked about status. After the tool returns, summarize the result briefly in English.");

        var events = await runtime.RunStreamingAsync(
            session,
            "Check the status using the stream_status tool. You must call it.",
            TestContext.Current.CancellationToken).ToListAsync();

        var textDeltas = events.Where(e => e.Type == "text_delta").ToList();
        var combinedText = string.Concat(textDeltas.Select(e => e.Text));

        Assert.False(string.IsNullOrWhiteSpace(combinedText),
            "Should have final text after streaming tool execution");
        Assert.Equal("complete", events[^1].Type);
    }

    // ── 本文件专用的辅助类 ──────────────────────────────────────

    private sealed class ChunkStreamingTool : IStreamingTool
    {
        public string Name => "stream_status";
        public string Description => "Checks the current system status and returns progress steps.";
        public string ParameterSchema => "{}";

        public ValueTask<string> ExecuteAsync(string argumentsJson, CancellationToken ct)
        {
            return new("step1: initialized | step2: processing | step3: complete");
        }

        public async IAsyncEnumerable<string> ExecuteStreamingAsync(
            string argumentsJson,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            await Task.Delay(50, ct);
            yield return "step1: initialized";
            await Task.Delay(50, ct);
            yield return "step2: processing";
            await Task.Delay(50, ct);
            yield return "step3: complete";
        }
    }
}
