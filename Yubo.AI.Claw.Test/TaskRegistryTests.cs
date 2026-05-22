using System.Collections.Concurrent;

namespace Yubo.AI.Claw.Tests;

public class TaskRegistryTests
{
    // ── Register / Find ───────────────────────────────────

    [Fact]
    public void Register_ReturnsState()
    {
        var registry = new TaskRegistry();
        var state = MakeState("t1", TaskType.Todo, TaskStatus.Pending);

        var result = registry.Register(state);

        Assert.Same(state, result);
    }

    [Fact]
    public void Find_ExistingTask_ReturnsState()
    {
        var registry = new TaskRegistry();
        registry.Register(MakeState("t1", TaskType.Todo, TaskStatus.Pending));

        var found = registry.Find("t1");

        Assert.NotNull(found);
        Assert.Equal("t1", found.Id);
    }

    [Fact]
    public void Find_NonExistent_ReturnsNull()
    {
        var registry = new TaskRegistry();
        Assert.Null(registry.Find("nonexistent"));
    }

    // ── ListByOwner ────────────────────────────────────────

    [Fact]
    public void ListByOwner_ReturnsOnlyMatchingOwner()
    {
        var registry = new TaskRegistry();
        registry.Register(MakeState("t1", TaskType.Todo, TaskStatus.Pending, ownerId: "session-a"));
        registry.Register(MakeState("t2", TaskType.Todo, TaskStatus.Pending, ownerId: "session-b"));
        registry.Register(MakeState("t3", TaskType.Delegation, TaskStatus.Running, ownerId: "session-a"));

        var results = registry.ListByOwner("session-a");

        Assert.Equal(2, results.Count);
        Assert.All(results, r => Assert.Equal("session-a", r.OwnerId));
    }

    [Fact]
    public void ListByOwner_NoMatch_ReturnsEmptyList()
    {
        var registry = new TaskRegistry();
        registry.Register(MakeState("t1", TaskType.Todo, TaskStatus.Pending, ownerId: "session-a"));

        var results = registry.ListByOwner("session-z");

        Assert.Empty(results);
    }

    // ── ListAll ────────────────────────────────────────────

    [Fact]
    public void ListAll_ReturnsAllTasks()
    {
        var registry = new TaskRegistry();
        registry.Register(MakeState("t1", TaskType.Todo, TaskStatus.Pending));
        registry.Register(MakeState("t2", TaskType.Delegation, TaskStatus.Running));

        var results = registry.ListAll();

        Assert.Equal(2, results.Count);
    }

    [Fact]
    public void ListAll_WithFilter_ReturnsOnlyMatchingType()
    {
        var registry = new TaskRegistry();
        registry.Register(MakeState("t1", TaskType.Todo, TaskStatus.Pending));
        registry.Register(MakeState("t2", TaskType.Delegation, TaskStatus.Running));
        registry.Register(MakeState("t3", TaskType.Todo, TaskStatus.Completed));

        var results = registry.ListAll(TaskType.Todo);

        Assert.Equal(2, results.Count);
        Assert.All(results, r => Assert.Equal(TaskType.Todo, r.Type));
    }

    // ── UpdateStatus ───────────────────────────────────────

    [Fact]
    public void UpdateStatus_ChangesStatus()
    {
        var registry = new TaskRegistry();
        registry.Register(MakeState("t1", TaskType.Todo, TaskStatus.Pending));

        var updated = registry.UpdateStatus("t1", TaskStatus.Completed);

        Assert.True(updated);
        Assert.Equal(TaskStatus.Completed, registry.Find("t1")!.Status);
    }

    [Fact]
    public void UpdateStatus_NonExistent_ReturnsFalse()
    {
        var registry = new TaskRegistry();
        Assert.False(registry.UpdateStatus("nonexistent", TaskStatus.Completed));
    }

    // ── SetOutput ──────────────────────────────────────────

    [Fact]
    public void SetOutput_StoresOutput()
    {
        var registry = new TaskRegistry();
        registry.Register(MakeState("t1", TaskType.Delegation, TaskStatus.Running));

        registry.SetOutput("t1", "task result here");

        Assert.Equal("task result here", registry.Find("t1")!.Output);
    }

    // ── KillAsync ──────────────────────────────────────────

    [Fact]
    public async Task KillAsync_WithCallback_InvokesCallback()
    {
        var registry = new TaskRegistry();
        var killedIds = new List<string>();
        registry.Register(
            MakeState("t1", TaskType.Process, TaskStatus.Running),
            killCallback: (id, ct) => { killedIds.Add(id); return new ValueTask<bool>(true); });

        var result = await registry.KillAsync("t1", CancellationToken.None);

        Assert.True(result);
        Assert.Equal(TaskStatus.Killed, registry.Find("t1")!.Status);
        Assert.Single(killedIds, "t1");
    }

    [Fact]
    public async Task KillAsync_WithoutCallback_MarksKilled()
    {
        var registry = new TaskRegistry();
        registry.Register(MakeState("t1", TaskType.Todo, TaskStatus.Pending));

        var result = await registry.KillAsync("t1", CancellationToken.None);

        Assert.True(result);
        Assert.Equal(TaskStatus.Killed, registry.Find("t1")!.Status);
    }

    [Fact]
    public async Task KillAsync_CallbackReturnsFalse_LeavesStatus()
    {
        var registry = new TaskRegistry();
        registry.Register(
            MakeState("t1", TaskType.Process, TaskStatus.Running),
            killCallback: (_, _) => new ValueTask<bool>(false));

        var result = await registry.KillAsync("t1", CancellationToken.None);

        Assert.False(result);
        Assert.Equal(TaskStatus.Running, registry.Find("t1")!.Status);
    }

    [Fact]
    public async Task KillAsync_NonExistent_ReturnsFalse()
    {
        var registry = new TaskRegistry();
        Assert.False(await registry.KillAsync("nonexistent", CancellationToken.None));
    }

    // ── Remove ─────────────────────────────────────────────

    [Fact]
    public void Remove_RemovesTask()
    {
        var registry = new TaskRegistry();
        registry.Register(MakeState("t1", TaskType.Todo, TaskStatus.Completed));

        var removed = registry.Remove("t1");

        Assert.True(removed);
        Assert.Null(registry.Find("t1"));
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
}
