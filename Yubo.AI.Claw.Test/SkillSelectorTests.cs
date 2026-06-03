namespace Yubo.AI.Claw.Tests;

public class SkillSelectorTests
{
    [Fact]
    public void Select_ExpandsSkill_WhenRecentContextMatchesTrigger()
    {
        var selector = new SkillSelector();
        var request = new TurnContextRequest
        {
            Message = "继续",
            RecentUserMessages = ["帮我做一个股票分析报告"],
            PreferFullSkillSet = false
        };

        var skills = new List<SkillDefinition>
        {
            new()
            {
                Name = "stock-data",
                Description = "Analyze stock market data",
                Instructions = "Use market data and news.",
                Location = "/skills/stock",
                Triggers = ["股票", "行情"]
            }
        };

        var result = selector.Select(request, skills);

        Assert.Single(result.BodySkills);
        Assert.Equal("stock-data", result.BodySkills[0].Name);
    }

    [Fact]
    public void Select_ExpandsSkill_WhenProfileExplicitlyEnablesIt_AndOtherSignalsExist()
    {
        var selector = new SkillSelector();
        var request = new TurnContextRequest
        {
            Message = "继续完善股票报告",
            SessionPromptNote = "当前在 stock 研究目录下工作",
            WorkingDirectory = "stock",
            EnabledSkillNames = ["stock-data"],
            PreferFullSkillSet = false
        };

        var skills = new List<SkillDefinition>
        {
            new()
            {
                Name = "stock-data",
                Description = "Analyze stock market data",
                Instructions = "Use market data and news.",
                Location = "/workspace/skills/stock",
                Tags = ["research", "stock"]
            }
        };

        var result = selector.Select(request, skills);

        Assert.Single(result.BodySkills);
        Assert.Contains(result.Decisions, d => d.Target == "stock-data" && d.Action == "expand");
    }

    [Fact]
    public void Select_LeavesSkillAsIndexOnly_WhenSignalsAreWeak()
    {
        var selector = new SkillSelector();
        var request = new TurnContextRequest
        {
            Message = "你好",
            PreferFullSkillSet = false
        };

        var skills = new List<SkillDefinition>
        {
            new()
            {
                Name = "stock-data",
                Description = "Analyze stock market data",
                Instructions = "Use market data and news.",
                Location = "/skills/stock",
                Tags = ["stock"]
            }
        };

        var result = selector.Select(request, skills);

        Assert.Empty(result.BodySkills);
        Assert.Contains(result.Decisions, d => d.Target == "stock-data" && d.Action == "index_only");
    }
}
