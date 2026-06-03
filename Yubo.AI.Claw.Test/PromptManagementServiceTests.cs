namespace Yubo.AI.Claw.Tests;

public class PromptManagementServiceTests
{
    [Fact]
    public async Task RefreshMcpCatalogAsync_ReturnsEmptyResult_WhenNoMcpToolRegistered()
    {
        var service = new PromptManagementService(
            new Yubo.AI.Claw.InMemoryStore(),
            () => "base prompt",
            () => [],
            () => [],
            () => [],
            () => McpToolCatalog.Empty,
            () => new CapabilityCatalog([]),
            new TurnContextAssembler(
                new PromptModuleSelector(),
                new SkillSelector(),
                new ToolSelector(),
                new McpSelector(),
                new ContextBudgetManager()));

        var result = await service.RefreshMcpCatalogAsync(CancellationToken.None);

        Assert.Empty(result.RefreshedServers);
        Assert.Empty(result.FailedServers);
        Assert.Empty(result.ToolDescriptors);
    }

    [Fact]
    public async Task GetEffectiveMcpToolCatalogAsync_MergesPersistedDynamicCatalogWithStaticCatalog()
    {
        var store = new Yubo.AI.Claw.InMemoryStore();
        var persistedCatalog = new McpToolCatalog(new Dictionary<string, IReadOnlyList<McpToolDescriptor>>
        {
            ["feishu-docs"] = [
                new McpToolDescriptor
                {
                    Name = "create_doc",
                    Description = "Dynamic refreshed description",
                    Tags = ["dynamic"]
                }
            ]
        });
        await McpToolCatalogPersistence.SaveAsync(store, persistedCatalog, CancellationToken.None);

        var staticCatalog = new McpToolCatalog(new Dictionary<string, IReadOnlyList<McpToolDescriptor>>
        {
            ["feishu-docs"] = [
                new McpToolDescriptor
                {
                    Name = "create_doc",
                    Description = "Static fallback description",
                    Tags = ["static"]
                },
                new McpToolDescriptor
                {
                    Name = "append_block",
                    Description = "Static-only fallback tool"
                }
            ]
        });

        var service = new PromptManagementService(
            store,
            () => "base prompt",
            () => [],
            () => [],
            () => [],
            () => staticCatalog,
            () => new CapabilityCatalog([]),
            new TurnContextAssembler(
                new PromptModuleSelector(),
                new SkillSelector(),
                new ToolSelector(),
                new McpSelector(),
                new ContextBudgetManager()));

        var effective = await service.GetEffectiveMcpToolCatalogAsync(CancellationToken.None);

        var feishuTools = effective.GetTools("feishu-docs").OrderBy(tool => tool.Name).ToList();
        Assert.Equal(["append_block", "create_doc"], feishuTools.Select(tool => tool.Name).ToList());
        var createDoc = Assert.Single(feishuTools, tool => tool.Name == "create_doc");
        Assert.Equal("Dynamic refreshed description", createDoc.Description);
        Assert.Contains("dynamic", createDoc.Tags);
        Assert.DoesNotContain("static", createDoc.Tags);
    }

    [Fact]
    public async Task BuildPreviewAsync_UsesSessionAndGoalContext_ForWeakFollowUp()
    {
        var store = new Yubo.AI.Claw.InMemoryStore();
        var goalStore = new GoalStore(store);
        var session = Session.WithId("session-1", "desktop", "user-1");
        session.SetPromptBinding("default", "workspace: D:\\Job\\self\\Yubo.AI.Claw");
        session.AddHistory(ChatTurn.User("请帮我搜索 AI 新闻"));
        session.SetRecentActivatedTools(["web_search"]);
        session.SetRecentActivatedMcpCapabilities(["feishu-docs.create_doc"]);
        await store.SaveSessionAsync(session, CancellationToken.None);

        var goal = new Goal
        {
            SessionId = session.Id,
            Description = "继续整理 AI 新闻日报",
            State = GoalState.Active
        };
        await goalStore.SaveAsync(goal, CancellationToken.None);

        var profile = new PromptProfile
        {
            Id = "default",
            Name = "Default"
        };

        var service = new PromptManagementService(
            store,
            () => "base prompt",
            () => [],
            () => [],
            () => [new StubTool("web_search", ToolExposure.OnDemand), new StubTool("read_file", ToolExposure.Direct)],
            () => McpToolCatalog.Empty,
            () => CapabilityCatalog.Create([], [], [new StubTool("web_search", ToolExposure.OnDemand), new StubTool("read_file", ToolExposure.Direct)]),
            new TurnContextAssembler(
                new PromptModuleSelector(),
                new SkillSelector(),
                new ToolSelector(),
                new McpSelector(),
                new ContextBudgetManager()));
        await service.SaveProfileAsync(profile, CancellationToken.None);

        var preview = await service.BuildPreviewAsync(
            "default",
            "继续",
            null,
            false,
            session,
            goal,
            CancellationToken.None);

        Assert.Equal(session.Id, preview.SessionId);
        Assert.Equal(GoalState.Active, preview.GoalState);
        Assert.Equal(goal.Description, preview.GoalDescription);
        Assert.Equal(session.SessionPromptNote, preview.SessionPromptNote);
        Assert.Contains("请帮我搜索 AI 新闻", preview.RecentUserMessages);
        Assert.Contains("web_search", preview.RecentActivatedTools);
        Assert.Contains("feishu-docs.create_doc", preview.RecentActivatedMcpCapabilities);
        Assert.Contains("web_search", preview.ActiveTools);
    }

    [Fact]
    public async Task BuildPreviewAsync_AllowsSessionPromptNoteOverride_WithoutMutatingSession()
    {
        var store = new Yubo.AI.Claw.InMemoryStore();
        var session = Session.WithId("session-2", "desktop", "user-2");
        session.SetPromptBinding("default", "workspace: D:\\Job\\self\\Yubo.AI.Claw");

        var service = new PromptManagementService(
            store,
            () => "base prompt",
            () => [],
            () => [],
            () => [new StubTool("read_file", ToolExposure.Direct)],
            () => McpToolCatalog.Empty,
            () => CapabilityCatalog.Create([], [], [new StubTool("read_file", ToolExposure.Direct)]),
            new TurnContextAssembler(
                new PromptModuleSelector(),
                new SkillSelector(),
                new ToolSelector(),
                new McpSelector(),
                new ContextBudgetManager()));
        await service.SaveProfileAsync(new PromptProfile { Id = "default", Name = "Default" }, CancellationToken.None);

        var preview = await service.BuildPreviewAsync(
            "default",
            "查看一下",
            "cwd: D:\\tmp\\sandbox",
            false,
            session,
            null,
            CancellationToken.None);

        Assert.Equal("cwd: D:\\tmp\\sandbox", preview.SessionPromptNote);
        Assert.Equal("cwd: D:\\tmp\\sandbox", preview.WorkingDirectory);
        Assert.Equal("workspace: D:\\Job\\self\\Yubo.AI.Claw", session.SessionPromptNote);
    }

    private sealed class StubTool(string name, ToolExposure exposure) : ITool
    {
        public string Name => name;
        public ToolExposure Exposure => exposure;
        public string Description => $"{name} stub tool";
        public string ParameterSchema => """{"type":"object","properties":{}}""";

        public ValueTask<string> ExecuteAsync(string argumentsJson, CancellationToken ct)
            => new($"Stub {name} executed");
    }
}
