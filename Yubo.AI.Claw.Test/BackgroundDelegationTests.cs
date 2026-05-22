using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Yubo.AI.Claw.Tests;

public class BackgroundDelegationTests
{
    // ── TaskListTool ───────────────────────────────────────

    [Fact]
    public async Task TaskList_ReturnsAllTasksForSession()
    {
        var registry = new TaskRegistry();
        var ctx = MakeContext();
        var sid = ctx.Session.Id;

        registry.Register(MakeState("t1", TaskType.Todo, TaskStatus.Pending, sid));
        registry.Register(MakeState("t2", TaskType.Delegation, TaskStatus.Running, sid));
        registry.Register(MakeState("t3", TaskType.Todo, TaskStatus.Completed, "other-session"));
        var tool = new TaskListTool(registry);

        var result = await tool.ExecuteAsync("{}", ctx, CancellationToken.None);

        var doc = JsonDocument.Parse(result);
        var tasks = doc.RootElement.GetProperty("tasks");
        Assert.Equal(2, tasks.GetArrayLength());
    }

    [Fact]
    public async Task TaskList_WithFilter_ReturnsOnlyMatchingType()
    {
        var registry = new TaskRegistry();
        var ctx = MakeContext();
        var sid = ctx.Session.Id;

        registry.Register(MakeState("t1", TaskType.Todo, TaskStatus.Pending, sid));
        registry.Register(MakeState("t2", TaskType.Delegation, TaskStatus.Running, sid));
        var tool = new TaskListTool(registry);

        var result = await tool.ExecuteAsync(
            JsonSerializer.Serialize(new { type = "delegation" }), ctx, CancellationToken.None);

        var doc = JsonDocument.Parse(result);
        var tasks = doc.RootElement.GetProperty("tasks");
        Assert.Equal(1, tasks.GetArrayLength());
    }

    [Fact]
    public async Task TaskList_WithStatusFilter_ReturnsMatching()
    {
        var registry = new TaskRegistry();
        var ctx = MakeContext();
        var sid = ctx.Session.Id;

        registry.Register(MakeState("t1", TaskType.Todo, TaskStatus.Pending, sid));
        registry.Register(MakeState("t2", TaskType.Todo, TaskStatus.Completed, sid));
        var tool = new TaskListTool(registry);

        var result = await tool.ExecuteAsync(
            JsonSerializer.Serialize(new { status = "completed" }), ctx, CancellationToken.None);

        var doc = JsonDocument.Parse(result);
        var tasks = doc.RootElement.GetProperty("tasks");
        Assert.Equal(1, tasks.GetArrayLength());
    }

    // ── TaskOutputTool ─────────────────────────────────────

    [Fact]
    public async Task TaskOutput_ReturnsOutput()
    {
        var registry = new TaskRegistry();
        var ctx = MakeContext();
        var sid = ctx.Session.Id;

        registry.Register(MakeState("t1", TaskType.Delegation, TaskStatus.Completed, sid));
        registry.SetOutput("t1", "task completed successfully");
        var tool = new TaskOutputTool(registry);

        var result = await tool.ExecuteAsync(
            JsonSerializer.Serialize(new { task_id = "t1" }), ctx, CancellationToken.None);

        Assert.Contains("task completed successfully", result);
    }

    [Fact]
    public async Task TaskOutput_UnknownId_ReturnsError()
    {
        var registry = new TaskRegistry();
        var tool = new TaskOutputTool(registry);

        var result = await tool.ExecuteAsync(
            JsonSerializer.Serialize(new { task_id = "nonexistent" }), MakeContext(), CancellationToken.None);

        Assert.Contains("error", result);
    }

    [Fact]
    public async Task TaskOutput_OtherSession_ReturnsError()
    {
        var registry = new TaskRegistry();
        var ctx1 = MakeContext();
        var ctx2 = MakeContext();

        registry.Register(MakeState("t1", TaskType.Delegation, TaskStatus.Completed, ctx1.Session.Id));
        var tool = new TaskOutputTool(registry);

        var result = await tool.ExecuteAsync(
            JsonSerializer.Serialize(new { task_id = "t1" }), ctx2, CancellationToken.None);

        Assert.Contains("error", result);
    }

    // ── TaskStopTool ───────────────────────────────────────

    [Fact]
    public async Task TaskStop_KillsRunningTask()
    {
        var registry = new TaskRegistry();
        var ctx = MakeContext();
        var sid = ctx.Session.Id;

        registry.Register(MakeState("t1", TaskType.Delegation, TaskStatus.Running, sid));
        var tool = new TaskStopTool(registry);

        var result = await tool.ExecuteAsync(
            JsonSerializer.Serialize(new { task_id = "t1" }), ctx, CancellationToken.None);

        Assert.Contains("killed", result);
        Assert.Equal(TaskStatus.Killed, registry.Find("t1")!.Status);
    }

    [Fact]
    public async Task TaskStop_UnknownId_ReturnsError()
    {
        var registry = new TaskRegistry();
        var tool = new TaskStopTool(registry);

        var result = await tool.ExecuteAsync(
            JsonSerializer.Serialize(new { task_id = "nonexistent" }), MakeContext(), CancellationToken.None);

        Assert.Contains("error", result);
    }

    [Fact]
    public async Task TaskStop_OtherSession_ReturnsError()
    {
        var registry = new TaskRegistry();
        var ctx1 = MakeContext();
        var ctx2 = MakeContext();

        registry.Register(MakeState("t1", TaskType.Delegation, TaskStatus.Running, ctx1.Session.Id));
        var tool = new TaskStopTool(registry);

        var result = await tool.ExecuteAsync(
            JsonSerializer.Serialize(new { task_id = "t1" }), ctx2, CancellationToken.None);

        Assert.Contains("error", result);
    }

    // ── DelegateTool background mode ──────────────────────

    [Fact]
    public async Task DelegateTool_BackgroundMode_RegistersTask()
    {
        var registry = new TaskRegistry();
        var chatClient = new TestChatClient("background result");
        var delegateTool = new DelegateTool(
            chatClient,
            [new AgentProfile { Name = "coder", SystemPrompt = "You are a coder." }],
            new DelegationConfig(),
            [],
            registry);

        var result = await delegateTool.ExecuteAsync(
            JsonSerializer.Serialize(new
            {
                agent = "coder",
                task = "write a function",
                run_in_background = true
            }),
            MakeContext(),
            CancellationToken.None);

        Assert.Contains("background", result);
        // Task should be registered in registry
        var tasks = registry.ListAll(TaskType.Delegation);
        Assert.Single(tasks);
    }

    [Fact]
    public async Task DelegateTool_ForegroundMode_DoesNotRegisterTask()
    {
        var registry = new TaskRegistry();
        var chatClient = new TestChatClient("foreground result");
        var delegateTool = new DelegateTool(
            chatClient,
            [new AgentProfile { Name = "coder", SystemPrompt = "You are a coder." }],
            new DelegationConfig(),
            [],
            registry);

        var result = await delegateTool.ExecuteAsync(
            JsonSerializer.Serialize(new { agent = "coder", task = "quick task" }),
            MakeContext(),
            CancellationToken.None);

        Assert.Contains("foreground result", result);
        Assert.Empty(registry.ListAll());
    }

    [Fact]
    public async Task DelegateTool_BackgroundMode_TaskCompletesEventually()
    {
        var registry = new TaskRegistry();
        var chatClient = new TestChatClient("done!");
        var delegateTool = new DelegateTool(
            chatClient,
            [new AgentProfile { Name = "coder", SystemPrompt = "You are a coder." }],
            new DelegationConfig(),
            [],
            registry);

        await delegateTool.ExecuteAsync(
            JsonSerializer.Serialize(new
            {
                agent = "coder",
                task = "background task",
                run_in_background = true
            }),
            MakeContext(),
            CancellationToken.None);

        // Give background task time to complete
        await Task.Delay(500);

        var task = registry.ListAll(TaskType.Delegation).FirstOrDefault();
        Assert.NotNull(task);
        Assert.Equal(TaskStatus.Completed, task.Status);
    }

    // ── 辅助方法 ────────────────────────────────────────────

    private static AgentTaskState MakeState(
        string id, TaskType type, TaskStatus status, string ownerId = "test-session")
    {
        return new AgentTaskState
        {
            Id = id,
            Type = type,
            Status = status,
            OwnerId = ownerId,
            Label = $"Test {id}"
        };
    }

    private static ToolExecutionContext MakeContext()
    {
        return new ToolExecutionContext
        {
            Session = new Session("test-channel", "test-sender"),
            ToolName = "task_list",
            ArgumentsJson = "{}"
        };
    }

    /// <summary>
    /// 真实的测试用 IChatClient，两个响应方法都返回预设文本。
    /// </summary>
    private sealed class TestChatClient(string response) : IChatClient
    {
        public ChatClientMetadata Metadata => new("test", null, "test-model");

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> chatMessages,
            ChatOptions? options = null,
            CancellationToken ct = default)
        {
            return Task.FromResult(new ChatResponse([new ChatMessage(ChatRole.Assistant, response)]));
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> chatMessages,
            ChatOptions? options = null,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.Yield();
            yield return new ChatResponseUpdate(ChatRole.Assistant, response);
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose() { }
    }
}
