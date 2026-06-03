namespace Yubo.AI.Claw.Tests;

public class StockSkillTests
{
    [Fact]
    public void StockSkill_FileExists()
    {
        var baseDir = AppContext.BaseDirectory;
        var projectDir = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..",
            "Yubo.AI.Claw", "Skills", "stock", "SKILL.md"));

        var candidates = new[]
        {
            projectDir,
            Path.Combine(baseDir, "..", "..", "..", "..", "Yubo.AI.Claw", "Skills", "stock", "SKILL.md"),
            Path.Combine(baseDir, "Skills", "stock", "SKILL.md"),
        };

        Assert.True(
            candidates.Any(File.Exists),
            $"SKILL.md not found. Tried: {string.Join(", ", candidates)}");
    }

    [Fact]
    public void StockSkill_ParsesCorrectly()
    {
        var skillContent = ReadSkillFile();
        var skill = SkillLoader.ParseSkillContent(skillContent, "/tmp/skills/stock");

        Assert.NotNull(skill);
        Assert.Equal("stock-data", skill.Name);
        Assert.NotEmpty(skill.Description);
    }

    [Fact]
    public void StockSkill_DescriptionContainsKeyword()
    {
        var skillContent = ReadSkillFile();
        var skill = SkillLoader.ParseSkillContent(skillContent, "/tmp/skills/stock");

        Assert.NotNull(skill);
        Assert.Contains("A", skill.Description);
    }

    [Fact]
    public void StockSkill_ContainsMarketRules()
    {
        var skillContent = ReadSkillFile();
        var skill = SkillLoader.ParseSkillContent(skillContent, "/tmp/skills/stock");

        Assert.NotNull(skill);
        Assert.Contains("sh", skill.Instructions);
        Assert.Contains("sz", skill.Instructions);
        Assert.Contains("bj", skill.Instructions);
    }

    [Fact]
    public void StockSkill_ContainsQuoteApi()
    {
        var skillContent = ReadSkillFile();
        var skill = SkillLoader.ParseSkillContent(skillContent, "/tmp/skills/stock");

        Assert.NotNull(skill);
        Assert.Contains("qt.gtimg.cn", skill.Instructions);
    }

    [Fact]
    public void StockSkill_ContainsNewsApi()
    {
        var skillContent = ReadSkillFile();
        var skill = SkillLoader.ParseSkillContent(skillContent, "/tmp/skills/stock");

        Assert.NotNull(skill);
        Assert.Contains("eastmoney", skill.Instructions);
    }

    [Fact]
    public void StockSkill_ContainsFieldParsingGuide()
    {
        var skillContent = ReadSkillFile();
        var skill = SkillLoader.ParseSkillContent(skillContent, "/tmp/skills/stock");

        Assert.NotNull(skill);
        Assert.Contains("价格", skill.Instructions);
    }

    [Fact]
    public void StockSkill_ContainsLimitRules()
    {
        var skillContent = ReadSkillFile();
        var skill = SkillLoader.ParseSkillContent(skillContent, "/tmp/skills/stock");

        Assert.NotNull(skill);
        Assert.Contains("10%", skill.Instructions);
        Assert.Contains("20%", skill.Instructions);
    }

    [Fact]
    public void StockSkill_ContainsAnalysisWorkflow()
    {
        var skillContent = ReadSkillFile();
        var skill = SkillLoader.ParseSkillContent(skillContent, "/tmp/skills/stock");

        Assert.NotNull(skill);
        Assert.Contains("分析", skill.Instructions);
    }

    [Fact]
    public void StockSkill_ContainsDisclaimer()
    {
        var skillContent = ReadSkillFile();
        var skill = SkillLoader.ParseSkillContent(skillContent, "/tmp/skills/stock");

        Assert.NotNull(skill);
        Assert.Contains("投资建议", skill.Instructions);
    }

    [Fact]
    public void StockSkill_ContainsCodeAutoDetection()
    {
        var skillContent = ReadSkillFile();
        var skill = SkillLoader.ParseSkillContent(skillContent, "/tmp/skills/stock");

        Assert.NotNull(skill);
        Assert.Contains("自动识别", skill.Instructions);
    }

    [Fact]
    public void StockSkill_InjectedIntoPrompt_ContainsAllKnowledge()
    {
        var skillContent = ReadSkillFile();
        var skill = SkillLoader.ParseSkillContent(skillContent, "/skills/stock")!;

        var skills = new List<SkillDefinition> { skill };
        var prompt = SkillPromptBuilder.BuildPrompt("你是一个有用的AI助手。", [], skills, skills);

        Assert.Contains("stock-data", prompt);
        Assert.Contains("qt.gtimg.cn", prompt);
        Assert.Contains("Available Skills", prompt);
    }

    [Fact]
    public void StockSkill_WithOtherSkills_AllPresent()
    {
        var skillContent = ReadSkillFile();
        var stockSkill = SkillLoader.ParseSkillContent(skillContent, "/skills/stock")!;

        var indexedSkills = new List<SkillDefinition>
        {
            new()
            {
                Name = "code-review",
                Description = "Reviews code",
                Instructions = "Check for bugs.",
                Location = "/tmp"
            },
            stockSkill
        };

        var prompt = SkillPromptBuilder.BuildPrompt("You are helpful.", [], indexedSkills, indexedSkills);

        Assert.Contains("code-review", prompt);
        Assert.Contains("stock-data", prompt);
        Assert.Contains("qt.gtimg.cn", prompt);
    }

    [Fact]
    public void StockSkill_CanLoadFromDirectory()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"stock-skill-test-{Guid.NewGuid():N}");
        var stockDir = Path.Combine(tempDir, "stock");
        Directory.CreateDirectory(stockDir);

        try
        {
            File.WriteAllText(Path.Combine(stockDir, "SKILL.md"), ReadSkillFile());

            var skills = SkillLoader.LoadFromDirectory(tempDir);

            Assert.Single(skills);
            Assert.Equal("stock-data", skills[0].Name);
            Assert.Contains("qt.gtimg.cn", skills[0].Instructions);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    private static string ReadSkillFile()
    {
        var baseDir = AppContext.BaseDirectory;
        var candidates = new[]
        {
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..",
                "Yubo.AI.Claw", "Skills", "stock", "SKILL.md")),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..",
                "Yubo.AI.Claw", "Skills", "stock", "SKILL.md")),
        };

        foreach (var path in candidates)
        {
            if (File.Exists(path))
                return File.ReadAllText(path);
        }

        throw new FileNotFoundException(
            $"stock/SKILL.md not found. Tried: {string.Join(", ", candidates)}");
    }
}
