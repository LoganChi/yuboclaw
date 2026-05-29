namespace Yubo.AI.Claw.Tests;

public class StockSkillTests
{
    // ── 文件存在性测试 ──────────────────────────────────────

    [Fact]
    public void StockSkill_FileExists()
    {
        // 相对于测试项目运行目录，向上找到 Skills 目录
        var baseDir = AppContext.BaseDirectory;
        var projectDir = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..",
            "Yubo.AI.Claw", "Skills", "stock", "SKILL.md"));

        // 宽松查找：直接按相对路径多试几级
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

    // ── SkillLoader 解析测试 ────────────────────────────────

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
        // 描述应包含 A 股、行情、新闻等关键词
        Assert.Contains("A 股", skill.Description);
    }

    // ── 领域知识完整性测试 ──────────────────────────────────

    [Fact]
    public void StockSkill_ContainsMarketRules()
    {
        var skillContent = ReadSkillFile();
        var skill = SkillLoader.ParseSkillContent(skillContent, "/tmp/skills/stock");

        Assert.NotNull(skill);
        // 必须包含市场前缀规则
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
        // 必须包含行情接口 URL
        Assert.Contains("qt.gtimg.cn", skill.Instructions);
    }

    [Fact]
    public void StockSkill_ContainsNewsApi()
    {
        var skillContent = ReadSkillFile();
        var skill = SkillLoader.ParseSkillContent(skillContent, "/tmp/skills/stock");

        Assert.NotNull(skill);
        // 必须包含新闻接口
        Assert.Contains("eastmoney", skill.Instructions);
    }

    [Fact]
    public void StockSkill_ContainsFieldParsingGuide()
    {
        var skillContent = ReadSkillFile();
        var skill = SkillLoader.ParseSkillContent(skillContent, "/tmp/skills/stock");

        Assert.NotNull(skill);
        // 必须包含字段索引说明，AI 需要这个来解析行情数据
        Assert.Contains("当前价格", skill.Instructions);
        Assert.Contains("涨跌幅", skill.Instructions);
        Assert.Contains("成交量", skill.Instructions);
    }

    [Fact]
    public void StockSkill_ContainsLimitRules()
    {
        var skillContent = ReadSkillFile();
        var skill = SkillLoader.ParseSkillContent(skillContent, "/tmp/skills/stock");

        Assert.NotNull(skill);
        // 必须包含涨跌停规则
        Assert.Contains("涨跌停", skill.Instructions);
        Assert.Contains("10%", skill.Instructions);
        Assert.Contains("20%", skill.Instructions);
    }

    [Fact]
    public void StockSkill_ContainsAnalysisWorkflow()
    {
        var skillContent = ReadSkillFile();
        var skill = SkillLoader.ParseSkillContent(skillContent, "/tmp/skills/stock");

        Assert.NotNull(skill);
        // 必须包含分析流程
        Assert.Contains("分析", skill.Instructions);
        Assert.Contains("行情", skill.Instructions);
        Assert.Contains("新闻", skill.Instructions);
    }

    [Fact]
    public void StockSkill_ContainsDisclaimer()
    {
        var skillContent = ReadSkillFile();
        var skill = SkillLoader.ParseSkillContent(skillContent, "/tmp/skills/stock");

        Assert.NotNull(skill);
        // 必须包含免责声明相关文字
        Assert.Contains("投资建议", skill.Instructions);
    }

    [Fact]
    public void StockSkill_ContainsCodeAutoDetection()
    {
        var skillContent = ReadSkillFile();
        var skill = SkillLoader.ParseSkillContent(skillContent, "/tmp/skills/stock");

        Assert.NotNull(skill);
        // 必须包含代码自动识别规则
        Assert.Contains("自动识别", skill.Instructions);
        Assert.Contains("6 开头", skill.Instructions);
    }

    // ── SkillPromptBuilder 集成测试 ──────────────────────────

    [Fact]
    public void StockSkill_InjectedIntoPrompt_ContainsAllKnowledge()
    {
        var skillContent = ReadSkillFile();
        var skill = SkillLoader.ParseSkillContent(skillContent, "/skills/stock")!;

        var skills = new List<SkillDefinition> { skill };
        var prompt = SkillPromptBuilder.BuildPrompt("你是一个有用的AI助手。", [], skills);

        Assert.Contains("stock-data", prompt);
        Assert.Contains("qt.gtimg.cn", prompt);
        Assert.Contains("Available Skills", prompt);
    }

    [Fact]
    public void StockSkill_WithOtherSkills_AllPresent()
    {
        var skillContent = ReadSkillFile();
        var stockSkill = SkillLoader.ParseSkillContent(skillContent, "/skills/stock")!;

        var skills = new List<SkillDefinition>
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

        var prompt = SkillPromptBuilder.BuildPrompt("You are helpful.", [], skills);

        Assert.Contains("code-review", prompt);
        Assert.Contains("stock-data", prompt);
        Assert.Contains("qt.gtimg.cn", prompt);
    }

    // ── LoadFromDirectory 集成测试 ───────────────────────────

    [Fact]
    public void StockSkill_CanLoadFromDirectory()
    {
        // 模拟完整的目录加载流程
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

    // ── 辅助方法 ────────────────────────────────────────────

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
