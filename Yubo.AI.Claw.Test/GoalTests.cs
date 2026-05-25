using System.Text.Json;

namespace Yubo.AI.Claw.Tests;

public class GoalTests
{
    // ── GoalBudget ──────────────────────────────────────────

    [Fact]
    public void GoalBudget_NoLimit_NeverExceeded()
    {
        var budget = new GoalBudget();
        budget.RecordTurn(99999);
        Assert.False(budget.IsBudgetExceeded);
    }

    [Fact]
    public void GoalBudget_WithLimit_ExceededAfterRecord()
    {
        var budget = new GoalBudget { TotalBudgetTokens = 100 };
        budget.RecordTurn(50);
        Assert.False(budget.IsBudgetExceeded);
        budget.RecordTurn(60);
        Assert.True(budget.IsBudgetExceeded);
    }

    [Fact]
    public void GoalBudget_RecordTurn_IncrementTurnCount()
    {
        var budget = new GoalBudget();
        Assert.Equal(0, budget.TurnCount);
        budget.RecordTurn(10);
        Assert.Equal(1, budget.TurnCount);
        budget.RecordTurn(20);
        Assert.Equal(2, budget.TurnCount);
        Assert.Equal(30, budget.ConsumedTokens);
    }

    [Fact]
    public void GoalBudget_WallClock_Exceeded()
    {
        var budget = new GoalBudget
        {
            WallClockLimit = TimeSpan.FromMilliseconds(1)
        };
        // 超时，因为 StartedAt 是 now，limit 是 1ms
        Thread.Sleep(5);
        Assert.True(budget.IsWallClockExceeded);
    }

    // ── GoalState 枚举 ──────────────────────────────────────

    [Fact]
    public void GoalState_EnumValues()
    {
        Assert.Equal(0, (int)GoalState.Active);
        Assert.Equal(1, (int)GoalState.Paused);
        Assert.Equal(2, (int)GoalState.Blocked);
        Assert.Equal(3, (int)GoalState.BudgetLimited);
        Assert.Equal(4, (int)GoalState.Complete);
    }

    // ── Goal 模型 ───────────────────────────────────────────

    [Fact]
    public void Goal_DefaultState_IsActive()
    {
        var goal = new Goal { SessionId = "s1", Description = "test" };
        Assert.Equal(GoalState.Active, goal.State);
        Assert.NotEmpty(goal.Id);
        Assert.Empty(goal.RecentFailureSignatures);
    }

    [Fact]
    public void Goal_Serialization_RoundTrip()
    {
        var original = new Goal
        {
            SessionId = "s1",
            Description = "重构项目",
            State = GoalState.Active,
            Budget = new GoalBudget { TotalBudgetTokens = 5000 }
        };
        original.Budget.RecordTurn(100);

        var json = original.ToJson();
        var restored = Goal.FromJson(json);

        Assert.NotNull(restored);
        Assert.Equal(original.Id, restored!.Id);
        Assert.Equal("重构项目", restored.Description);
        Assert.Equal(GoalState.Active, restored.State);
        Assert.Equal(5000, restored.Budget.TotalBudgetTokens);
        Assert.Equal(100, restored.Budget.ConsumedTokens);
        Assert.Equal(1, restored.Budget.TurnCount);
    }

    [Fact]
    public void Goal_FromJson_InvalidJson_ReturnsNull()
    {
        Assert.Null(Goal.FromJson("not json at all"));
        Assert.Null(Goal.FromJson(""));
    }

    // ── GoalConfig ──────────────────────────────────────────

    [Fact]
    public void GoalConfig_Defaults()
    {
        var config = new GoalConfig();
        Assert.Equal(100, config.MaxTurns);
        Assert.Equal(3, config.BlockedThreshold);
        Assert.Null(config.DefaultBudgetTokens);
        Assert.Equal(5, config.ProgressReportInterval);
    }

    // ── GoalStore（内存） ───────────────────────────────────

    [Fact]
    public async Task GoalStore_SaveAndLoad()
    {
        var store = new GoalStore(new InMemoryStore());
        var goal = new Goal { SessionId = "s1", Description = "test goal" };

        await store.SaveAsync(goal, CancellationToken.None);
        var loaded = await store.LoadAsync("s1", CancellationToken.None);

        Assert.NotNull(loaded);
        Assert.Equal("test goal", loaded!.Description);
        Assert.Equal(goal.Id, loaded.Id);
    }

    [Fact]
    public async Task GoalStore_Load_NotFound()
    {
        var store = new GoalStore(new InMemoryStore());
        var result = await store.LoadAsync("nonexistent", CancellationToken.None);
        Assert.Null(result);
    }

    [Fact]
    public async Task GoalStore_Delete()
    {
        var store = new GoalStore(new InMemoryStore());
        var goal = new Goal { SessionId = "s1", Description = "to delete" };
        await store.SaveAsync(goal, CancellationToken.None);

        await store.DeleteAsync("s1", CancellationToken.None);
        var loaded = await store.LoadAsync("s1", CancellationToken.None);

        Assert.Null(loaded);
    }

    [Fact]
    public async Task GoalStore_UpdateAndReload()
    {
        var store = new GoalStore(new InMemoryStore());
        var goal = new Goal { SessionId = "s1", Description = "v1" };
        await store.SaveAsync(goal, CancellationToken.None);

        goal.Description = "v2";
        await store.SaveAsync(goal, CancellationToken.None);

        var loaded = await store.LoadAsync("s1", CancellationToken.None);
        Assert.Equal("v2", loaded!.Description);
    }

    // ── CreateGoalTool ──────────────────────────────────────

    [Fact]
    public async Task CreateGoal_CreatesGoal()
    {
        var store = new GoalStore(new InMemoryStore());
        var tool = new CreateGoalTool(store, new GoalConfig());
        var ctx = MakeContext();
        var json = MakeJson(new { description = "Build the API" });

        var result = await tool.ExecuteAsync(json, ctx, CancellationToken.None);

        Assert.Contains("Goal created", result);
        var doc = JsonDocument.Parse(result);
        Assert.Equal("Build the API", doc.RootElement.GetProperty("description").GetString());
        Assert.Equal("active", doc.RootElement.GetProperty("state").GetString());
    }

    [Fact]
    public async Task CreateGoal_Duplicate_ReturnsExisting()
    {
        var store = new GoalStore(new InMemoryStore());
        var tool = new CreateGoalTool(store, new GoalConfig());
        var ctx = MakeContext();

        await tool.ExecuteAsync(MakeJson(new { description = "First" }), ctx, CancellationToken.None);
        var result = await tool.ExecuteAsync(MakeJson(new { description = "Second" }), ctx, CancellationToken.None);

        Assert.Contains("already exists", result);
        // 验证描述没变
        var doc = JsonDocument.Parse(result);
        Assert.Equal("First", doc.RootElement.GetProperty("description").GetString());
    }

    [Fact]
    public async Task CreateGoal_AutoCleanup_CompleteGoal()
    {
        var store = new GoalStore(new InMemoryStore());
        var tool = new CreateGoalTool(store, new GoalConfig());
        var ctx = MakeContext();

        // 创建并手动设为 Complete
        await tool.ExecuteAsync(MakeJson(new { description = "Old" }), ctx, CancellationToken.None);
        var oldGoal = await store.LoadAsync(ctx.Session.Id, CancellationToken.None);
        oldGoal!.State = GoalState.Complete;
        await store.SaveAsync(oldGoal, CancellationToken.None);

        // 再次创建 → 应自动清理旧的
        var result = await tool.ExecuteAsync(MakeJson(new { description = "New" }), ctx, CancellationToken.None);

        Assert.Contains("Goal created", result);
        var doc = JsonDocument.Parse(result);
        Assert.Equal("New", doc.RootElement.GetProperty("description").GetString());
    }

    [Fact]
    public async Task CreateGoal_MissingDescription_ReturnsError()
    {
        var store = new GoalStore(new InMemoryStore());
        var tool = new CreateGoalTool(store, new GoalConfig());

        var result = await tool.ExecuteAsync("{}", MakeContext(), CancellationToken.None);
        Assert.Contains("error", result.ToLower());
    }

    [Fact]
    public async Task CreateGoal_WithBudget()
    {
        var store = new GoalStore(new InMemoryStore());
        var tool = new CreateGoalTool(store, new GoalConfig());
        var ctx = MakeContext();
        var json = MakeJson(new { description = "Budget test", budget_tokens = 5000 });

        var result = await tool.ExecuteAsync(json, ctx, CancellationToken.None);

        var doc = JsonDocument.Parse(result);
        Assert.Equal(5000, doc.RootElement.GetProperty("budgetTokens").GetInt32());
    }

    [Fact]
    public async Task CreateGoal_DefaultBudget_FromConfig()
    {
        var store = new GoalStore(new InMemoryStore());
        var config = new GoalConfig { DefaultBudgetTokens = 10000 };
        var tool = new CreateGoalTool(store, config);
        var ctx = MakeContext();

        var result = await tool.ExecuteAsync(
            MakeJson(new { description = "Default budget" }), ctx, CancellationToken.None);

        var doc = JsonDocument.Parse(result);
        Assert.Equal(10000, doc.RootElement.GetProperty("budgetTokens").GetInt32());
    }

    [Fact]
    public async Task CreateGoal_WithoutContext_ReturnsError()
    {
        var store = new GoalStore(new InMemoryStore());
        var tool = new CreateGoalTool(store, new GoalConfig());

        var result = await tool.ExecuteAsync("{}", CancellationToken.None);
        Assert.Contains("error", result.ToLower());
    }

    // ── GetGoalTool ─────────────────────────────────────────

    [Fact]
    public async Task GetGoal_NoGoal_ReturnsHasGoalFalse()
    {
        var store = new GoalStore(new InMemoryStore());
        var tool = new GetGoalTool(store);

        var result = await tool.ExecuteAsync("{}", MakeContext(), CancellationToken.None);

        var doc = JsonDocument.Parse(result);
        Assert.False(doc.RootElement.GetProperty("hasGoal").GetBoolean());
    }

    [Fact]
    public async Task GetGoal_WithGoal_ReturnsStatus()
    {
        var store = new GoalStore(new InMemoryStore());
        var ctx = MakeContext();
        var createTool = new CreateGoalTool(store, new GoalConfig());
        await createTool.ExecuteAsync(
            MakeJson(new { description = "Test" }), ctx, CancellationToken.None);

        var getTool = new GetGoalTool(store);
        var result = await getTool.ExecuteAsync("{}", ctx, CancellationToken.None);

        var doc = JsonDocument.Parse(result);
        Assert.True(doc.RootElement.GetProperty("hasGoal").GetBoolean());
        Assert.Equal("Test", doc.RootElement.GetProperty("description").GetString());
    }

    // ── UpdateGoalTool ──────────────────────────────────────

    [Fact]
    public async Task UpdateGoal_Complete()
    {
        var store = new GoalStore(new InMemoryStore());
        var ctx = MakeContext();
        var createTool = new CreateGoalTool(store, new GoalConfig());
        await createTool.ExecuteAsync(
            MakeJson(new { description = "Test" }), ctx, CancellationToken.None);

        var updateTool = new UpdateGoalTool(store, new GoalConfig());
        var result = await updateTool.ExecuteAsync(
            MakeJson(new { status = "complete", summary = "Done!", completion_evidence = "- Test passed" }), ctx, CancellationToken.None);

        var doc = JsonDocument.Parse(result);
        Assert.Equal("active", doc.RootElement.GetProperty("previousState").GetString());
        Assert.Equal("complete", doc.RootElement.GetProperty("newState").GetString());
    }

    [Fact]
    public async Task UpdateGoal_Blocked()
    {
        var store = new GoalStore(new InMemoryStore());
        var ctx = MakeContext();
        var createTool = new CreateGoalTool(store, new GoalConfig());
        await createTool.ExecuteAsync(
            MakeJson(new { description = "Test" }), ctx, CancellationToken.None);

        var updateTool = new UpdateGoalTool(store, new GoalConfig());
        var result = await updateTool.ExecuteAsync(
            MakeJson(new { status = "blocked", blocked_reason = "Cannot proceed" }), ctx, CancellationToken.None);

        var doc = JsonDocument.Parse(result);
        Assert.Equal("blocked", doc.RootElement.GetProperty("newState").GetString());
    }

    [Fact]
    public async Task UpdateGoal_NoGoal_ReturnsError()
    {
        var store = new GoalStore(new InMemoryStore());
        var tool = new UpdateGoalTool(store, new GoalConfig());

        var result = await tool.ExecuteAsync(
            MakeJson(new { status = "blocked", blocked_reason = "test" }), MakeContext(), CancellationToken.None);
        Assert.Contains("error", result.ToLower());
    }

    [Fact]
    public async Task UpdateGoal_InvalidStatus_ReturnsError()
    {
        var store = new GoalStore(new InMemoryStore());
        var ctx = MakeContext();
        var createTool = new CreateGoalTool(store, new GoalConfig());
        await createTool.ExecuteAsync(
            MakeJson(new { description = "Test" }), ctx, CancellationToken.None);

        var updateTool = new UpdateGoalTool(store, new GoalConfig());
        var result = await updateTool.ExecuteAsync(
            MakeJson(new { status = "paused" }), ctx, CancellationToken.None);
        Assert.Contains("error", result.ToLower());
    }

    // ── 阻塞检测逻辑（通过 Goal 模型直接测试） ─────────────

    [Fact]
    public void BlockedDetection_ThreeSameSignatures_Trigger()
    {
        var goal = new Goal { SessionId = "s1", Description = "test" };
        var config = new GoalConfig { BlockedThreshold = 3 };

        // 连续 3 次相同签名
        for (var i = 0; i < config.BlockedThreshold; i++)
            goal.RecentFailureSignatures.Add("max_iterations");

        var blocked = goal.RecentFailureSignatures.Count >= config.BlockedThreshold
            && goal.RecentFailureSignatures.All(s => s == "max_iterations");

        Assert.True(blocked);
    }

    [Fact]
    public void BlockedDetection_MixedSignatures_NotBlocked()
    {
        var goal = new Goal { SessionId = "s1", Description = "test" };
        goal.RecentFailureSignatures.Add("max_iterations");
        goal.RecentFailureSignatures.Add("token_budget");
        goal.RecentFailureSignatures.Add("max_iterations");

        var blocked = goal.RecentFailureSignatures.Count >= 3
            && goal.RecentFailureSignatures.All(s => s == "max_iterations");

        Assert.False(blocked);
    }

    // ── Prompt 模板 ─────────────────────────────────────────

    [Fact]
    public void ContinuationPrompt_ContainsGoalDescription()
    {
        var goal = new Goal { SessionId = "s1", Description = "重构 Parser 模块" };
        goal.Budget.RecordTurn(0); // TurnCount = 1

        var prompt = ContinuationPrompt.Render(goal);

        Assert.Contains("重构 Parser 模块", prompt);
        Assert.Contains("<goal_context>", prompt);
        Assert.Contains("第 1 个 Turn", prompt);
    }

    [Fact]
    public void ContinuationPrompt_WithSummary_IncludesSummary()
    {
        var goal = new Goal { SessionId = "s1", Description = "test", Summary = "已完成 50%" };
        goal.Budget.RecordTurn(0);

        var prompt = ContinuationPrompt.Render(goal);

        Assert.Contains("已完成 50%", prompt);
    }

    [Fact]
    public void ContinuationPrompt_WithoutSummary_NoSummaryLine()
    {
        var goal = new Goal { SessionId = "s1", Description = "test" };
        goal.Budget.RecordTurn(0);

        var prompt = ContinuationPrompt.Render(goal);

        Assert.DoesNotContain("上次进度", prompt);
    }

    [Fact]
    public void BudgetLimitPrompt_ContainsBudgetInfo()
    {
        var goal = new Goal
        {
            SessionId = "s1",
            Description = "test",
            Budget = new GoalBudget { TotalBudgetTokens = 1000 }
        };
        goal.Budget.RecordTurn(950);

        var prompt = BudgetLimitPrompt.Render(goal);

        Assert.Contains("950/1000", prompt);
        Assert.Contains("预算即将耗尽", prompt);
    }

    [Fact]
    public void ObjectiveUpdatedPrompt_ContainsNewDescription()
    {
        var goal = new Goal { SessionId = "s1", Description = "新目标" };
        var prompt = ObjectiveUpdatedPrompt.Render(goal);

        Assert.Contains("新目标", prompt);
        Assert.Contains("新目标取代旧目标", prompt);
    }

    // ── 辅助方法 ────────────────────────────────────────────

    private static ToolExecutionContext MakeContext()
        => new()
        {
            Session = new Session("test-channel", "test-sender"),
            ToolName = "test",
            ArgumentsJson = "{}"
        };

    private static string MakeJson(object obj)
        => JsonSerializer.Serialize(obj);
}
