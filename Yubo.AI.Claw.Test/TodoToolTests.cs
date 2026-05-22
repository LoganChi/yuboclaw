using System.Text.Json;

namespace Yubo.AI.Claw.Tests;

public class TodoToolTests
{
    // ── add ────────────────────────────────────────────────

    [Fact]
    public async Task Add_ReturnsTodoWithId()
    {
        var tool = MakeTool();
        var json = MakeJson(new { action = "add", subject = "Write tests" });

        var result = await tool.ExecuteAsync(json, MakeContext(), CancellationToken.None);

        Assert.Contains("Write tests", result);
        var doc = JsonDocument.Parse(result);
        Assert.True(doc.RootElement.TryGetProperty("id", out _));
    }

    [Fact]
    public async Task Add_WithDescription_StoresDescription()
    {
        var tool = MakeTool();
        var json = MakeJson(new { action = "add", subject = "Fix bug", description = "Fix the null ref in Parser" });

        var result = await tool.ExecuteAsync(json, MakeContext(), CancellationToken.None);

        Assert.Contains("Fix the null ref in Parser", result);
    }

    [Fact]
    public async Task Add_MissingSubject_ReturnsError()
    {
        var tool = MakeTool();
        var json = MakeJson(new { action = "add" });

        var result = await tool.ExecuteAsync(json, MakeContext(), CancellationToken.None);

        Assert.Contains("error", result);
    }

    // ── list ───────────────────────────────────────────────

    [Fact]
    public async Task List_ReturnsAllTodosForSession()
    {
        var tool = MakeTool();
        var session1 = MakeContext();
        var session2 = MakeContext();
        await tool.ExecuteAsync(MakeJson(new { action = "add", subject = "Task A" }), session1, CancellationToken.None);
        await tool.ExecuteAsync(MakeJson(new { action = "add", subject = "Task B" }), session1, CancellationToken.None);
        await tool.ExecuteAsync(MakeJson(new { action = "add", subject = "Task C" }), session2, CancellationToken.None);

        var result = await tool.ExecuteAsync(MakeJson(new { action = "list" }), session1, CancellationToken.None);

        var doc = JsonDocument.Parse(result);
        var items = doc.RootElement.GetProperty("items");
        Assert.Equal(2, items.GetArrayLength());
    }

    [Fact]
    public async Task List_Empty_ReturnsEmptyArray()
    {
        var tool = MakeTool();

        var result = await tool.ExecuteAsync(MakeJson(new { action = "list" }), MakeContext(), CancellationToken.None);

        var doc = JsonDocument.Parse(result);
        var items = doc.RootElement.GetProperty("items");
        Assert.Equal(0, items.GetArrayLength());
    }

    // ── update ─────────────────────────────────────────────

    [Fact]
    public async Task Update_ChangesSubject()
    {
        var tool = MakeTool();
        var ctx = MakeContext();
        var addResult = await tool.ExecuteAsync(
            MakeJson(new { action = "add", subject = "Old subject" }), ctx, CancellationToken.None);
        var id = JsonDocument.Parse(addResult).RootElement.GetProperty("id").GetString()!;

        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "update", id, subject = "New subject" }), ctx, CancellationToken.None);

        Assert.Contains("New subject", result);
    }

    [Fact]
    public async Task Update_StatusRunning_SetsStatus()
    {
        var tool = MakeTool();
        var ctx = MakeContext();
        var addResult = await tool.ExecuteAsync(
            MakeJson(new { action = "add", subject = "Test" }), ctx, CancellationToken.None);
        var id = JsonDocument.Parse(addResult).RootElement.GetProperty("id").GetString()!;

        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "update", id, status = "running" }), ctx, CancellationToken.None);

        Assert.Contains("running", result);
    }

    [Fact]
    public async Task Update_UnknownId_ReturnsError()
    {
        var tool = MakeTool();

        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "update", id = "nonexistent", subject = "X" }), MakeContext(), CancellationToken.None);

        Assert.Contains("error", result);
    }

    // ── complete ───────────────────────────────────────────

    [Fact]
    public async Task Complete_MarksTodoDone()
    {
        var tool = MakeTool();
        var ctx = MakeContext();
        var addResult = await tool.ExecuteAsync(
            MakeJson(new { action = "add", subject = "Done me" }), ctx, CancellationToken.None);
        var id = JsonDocument.Parse(addResult).RootElement.GetProperty("id").GetString()!;

        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "complete", id }), ctx, CancellationToken.None);

        Assert.Contains("completed", result);
    }

    [Fact]
    public async Task Complete_AlsoSetsTaskRegistryCompleted()
    {
        var registry = new TaskRegistry();
        var tool = MakeTool(registry);
        var ctx = MakeContext();
        var addResult = await tool.ExecuteAsync(
            MakeJson(new { action = "add", subject = "Registry check" }), ctx, CancellationToken.None);
        var id = JsonDocument.Parse(addResult).RootElement.GetProperty("id").GetString()!;

        await tool.ExecuteAsync(MakeJson(new { action = "complete", id }), ctx, CancellationToken.None);

        var task = registry.Find(id);
        Assert.NotNull(task);
        Assert.Equal(TaskStatus.Completed, task.Status);
    }

    [Fact]
    public async Task Complete_UnknownId_ReturnsError()
    {
        var tool = MakeTool();

        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "complete", id = "nonexistent" }), MakeContext(), CancellationToken.None);

        Assert.Contains("error", result);
    }

    // ── remove ─────────────────────────────────────────────

    [Fact]
    public async Task Remove_DeletesTodo()
    {
        var tool = MakeTool();
        var ctx = MakeContext();
        var addResult = await tool.ExecuteAsync(
            MakeJson(new { action = "add", subject = "Remove me" }), ctx, CancellationToken.None);
        var id = JsonDocument.Parse(addResult).RootElement.GetProperty("id").GetString()!;

        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "remove", id }), ctx, CancellationToken.None);

        Assert.Contains("removed", result);

        // verify it's gone from list
        var listResult = await tool.ExecuteAsync(
            MakeJson(new { action = "list" }), ctx, CancellationToken.None);
        var listDoc = JsonDocument.Parse(listResult);
        Assert.Equal(0, listDoc.RootElement.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task Remove_AlsoRemovesFromRegistry()
    {
        var registry = new TaskRegistry();
        var tool = MakeTool(registry);
        var ctx = MakeContext();
        var addResult = await tool.ExecuteAsync(
            MakeJson(new { action = "add", subject = "Registry remove" }), ctx, CancellationToken.None);
        var id = JsonDocument.Parse(addResult).RootElement.GetProperty("id").GetString()!;

        await tool.ExecuteAsync(MakeJson(new { action = "remove", id }), ctx, CancellationToken.None);

        Assert.Null(registry.Find(id));
    }

    // ── unknown action ─────────────────────────────────────

    [Fact]
    public async Task UnknownAction_ReturnsError()
    {
        var tool = MakeTool();

        var result = await tool.ExecuteAsync(
            MakeJson(new { action = "fly_to_moon" }), MakeContext(), CancellationToken.None);

        Assert.Contains("error", result);
    }

    // ── 辅助方法 ────────────────────────────────────────────

    private static TodoTool MakeTool(TaskRegistry? registry = null)
    {
        registry ??= new TaskRegistry();
        return new TodoTool(registry);
    }

    private static ToolExecutionContext MakeContext(string? channelId = null)
    {
        // 每个 Session 实例自动生成唯一 Id，channelId 用于区分不同会话
        return new ToolExecutionContext
        {
            Session = new Session(channelId ?? "test-channel", "test-sender"),
            ToolName = "todo",
            ArgumentsJson = "{}"
        };
    }

    private static string MakeJson(object obj)
        => JsonSerializer.Serialize(obj);
}
