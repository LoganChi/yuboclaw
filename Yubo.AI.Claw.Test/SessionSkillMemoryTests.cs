namespace Yubo.AI.Claw.Tests;

public class SessionSkillMemoryTests
{
    [Fact]
    public void Session_PersistsRecentActivatedSkills_InDtoRoundTrip()
    {
        var session = Session.WithId("s1", "web", "u1");
        session.SetRecentActivatedSkills(["stock-data", "report-flow"]);
        session.SetRecentActivatedTools(["web_fetch", "shell"]);
        session.SetRecentActivatedMcpCapabilities(["feishu-docs.create_doc", "browser"]);

        var dto = session.ToDto();
        var restored = Session.FromDto(dto);

        Assert.Equal(["stock-data", "report-flow"], restored.RecentActivatedSkills);
        Assert.Equal(["web_fetch", "shell"], restored.RecentActivatedTools);
        Assert.Equal(["feishu-docs.create_doc", "browser"], restored.RecentActivatedMcpCapabilities);
    }

    [Fact]
    public void RolloutReconstructor_RestoresRecentActivatedCapabilities_FromLatestTurnContext()
    {
        var items = new List<RolloutItem>
        {
            new SessionMetaItem { SessionId = "s1", ChannelId = "web", SenderId = "u1" },
            new MessageItem { Role = "user", Content = "analyze stock" },
            new TurnContextItem
            {
                TurnNumber = 1,
                TotalInputTokens = 10,
                TotalOutputTokens = 5,
                ContextTokens = 20,
                Plan = new TurnContextPlanSnapshot
                {
                    ExpandedSkills = ["stock-data", "report-flow"],
                    VisibleTools = ["web_fetch", "shell"],
                    McpCapabilities = ["feishu-docs.create_doc", "browser"]
                }
            }
        };

        var session = RolloutReconstructor.ReconstructFromItems(items);

        Assert.NotNull(session);
        Assert.Equal(["stock-data", "report-flow"], session.RecentActivatedSkills);
        Assert.Equal(["web_fetch", "shell"], session.RecentActivatedTools);
        Assert.Equal(["feishu-docs.create_doc", "browser"], session.RecentActivatedMcpCapabilities);
    }

    [Fact]
    public void TurnContextRequest_FromSession_CarriesRecentActivatedCapabilities()
    {
        var session = Session.WithId("s1", "web", "u1");
        session.SetRecentActivatedSkills(["stock-data"]);
        session.SetRecentActivatedTools(["web_fetch"]);
        session.SetRecentActivatedMcpCapabilities(["feishu-docs.create_doc"]);

        var request = TurnContextRequest.FromSession(session, "continue");

        Assert.Equal(["stock-data"], request.RecentActivatedSkills);
        Assert.Equal(["web_fetch"], request.RecentActivatedTools);
        Assert.Equal(["feishu-docs.create_doc"], request.RecentActivatedMcpCapabilities);
    }

    [Fact]
    public void TurnContextPlanSnapshot_FromPlan_PersistsRecentActivatedCapabilities()
    {
        var request = new TurnContextRequest
        {
            Message = "continue",
            RecentActivatedSkills = ["stock-data"],
            RecentActivatedTools = ["web_fetch"],
            RecentActivatedMcpCapabilities = ["feishu-docs.create_doc"]
        };

        var plan = new TurnContextPlan
        {
            Request = request,
            Catalog = new CapabilityCatalog([]),
            PromptModules = [],
            IndexedSkills = [],
            Skills = [],
            VisibleTools = [],
            McpCapabilities = [],
            ActivatedCapabilities = [],
            Decisions = [],
            SystemPrompt = "base",
            BudgetReport = new ContextBudgetReport(),
            AppliedProfileId = "default"
        };

        var snapshot = TurnContextPlanSnapshot.FromPlan(plan);

        Assert.Equal(["stock-data"], snapshot.RecentActivatedSkills);
        Assert.Equal(["web_fetch"], snapshot.RecentActivatedTools);
        Assert.Equal(["feishu-docs.create_doc"], snapshot.RecentActivatedMcpCapabilities);
    }
}
