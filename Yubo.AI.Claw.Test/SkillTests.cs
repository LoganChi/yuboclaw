namespace Yubo.AI.Claw.Tests;

public class SkillTests
{
    [Fact]
    public void SkillLoader_ParseContent_CorrectNameAndInstructions()
    {
        var content = """
            ---
            name: code-review
            description: Reviews code for quality issues
            ---
            When reviewing code, check for:
            1. Security vulnerabilities
            2. Performance issues
            3. Code style consistency
            """;

        var skill = SkillLoader.ParseSkillContent(content, "/tmp/skills/code-review");

        Assert.NotNull(skill);
        Assert.Equal("code-review", skill.Name);
        Assert.Equal("Reviews code for quality issues", skill.Description);
        Assert.Contains("Security vulnerabilities", skill.Instructions);
        Assert.Contains("Performance issues", skill.Instructions);
    }

    [Fact]
    public void SkillLoader_ParseContent_WithMetadata()
    {
        var content = """
            ---
            name: deploy
            description: Deploy to production
            metadata: {"openclaw":{"always":true,"os":["linux"],"requires":{"env":["DEPLOY_KEY"]}}}
            ---
            Deploy the application using the configured pipeline.
            """;

        var skill = SkillLoader.ParseSkillContent(content, "/tmp/skills/deploy");

        Assert.NotNull(skill);
        Assert.Equal("deploy", skill.Name);
        Assert.True(skill.Metadata.Always);
        Assert.Contains("linux", skill.Metadata.Os);
        Assert.Contains("DEPLOY_KEY", skill.Metadata.RequireEnv);
    }

    [Fact]
    public void SkillLoader_ParseContent_NoFrontmatter_ReturnsNull()
    {
        var content = "Just some text without frontmatter";
        var skill = SkillLoader.ParseSkillContent(content, "/tmp");
        Assert.Null(skill);
    }

    [Fact]
    public void SkillLoader_ParseContent_NoName_ReturnsNull()
    {
        var content = """
            ---
            description: No name skill
            ---
            Some instructions
            """;

        var skill = SkillLoader.ParseSkillContent(content, "/tmp");
        Assert.Null(skill);
    }

    [Fact]
    public void SkillLoader_ParseContent_BaseDirReplacement()
    {
        var content = """
            ---
            name: test-skill
            description: Test
            ---
            Files are at {baseDir}/data
            """;

        var skill = SkillLoader.ParseSkillContent(content, "/custom/path");
        Assert.Contains("/custom/path/data", skill!.Instructions);
        Assert.DoesNotContain("{baseDir}", skill.Instructions);
    }

    [Fact]
    public void SkillLoader_LoadFromDirectory_ReturnsSkills()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"skills-test-{Guid.NewGuid():N}");
        var skillDir = Path.Combine(tempDir, "my-skill");
        Directory.CreateDirectory(skillDir);

        try
        {
            var skillContent = """
                ---
                name: my-skill
                description: A test skill
                ---
                Do something useful.
                """;
            File.WriteAllText(Path.Combine(skillDir, "SKILL.md"), skillContent);

            var skills = SkillLoader.LoadFromDirectory(tempDir);

            Assert.Single(skills);
            Assert.Equal("my-skill", skills[0].Name);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void SkillLoader_LoadFromNonexistentDirectory_ReturnsEmpty()
    {
        var skills = SkillLoader.LoadFromDirectory("/nonexistent/path");
        Assert.Empty(skills);
    }

    [Fact]
    public void SkillPromptBuilder_InjectSkill_SystemPromptContainsInstructions()
    {
        var skills = new List<SkillDefinition>
        {
            new()
            {
                Name = "translator",
                Description = "Translates text between languages",
                Instructions = "Always translate to the requested language. Preserve formatting.",
                Location = "/tmp"
            }
        };

        var prompt = SkillPromptBuilder.BuildPrompt(
            "You are a helpful assistant.",
            [],
            skills,
            skills);

        Assert.Contains("You are a helpful assistant", prompt);
        Assert.Contains("translator", prompt);
        Assert.Contains("Always translate to the requested language", prompt);
        Assert.Contains("Available Skills", prompt);
    }

    [Fact]
    public void SkillPromptBuilder_NoSkills_ReturnsBasePrompt()
    {
        var prompt = SkillPromptBuilder.BuildPrompt(
            "Base prompt.",
            [],
            Array.Empty<SkillDefinition>(),
            Array.Empty<SkillDefinition>());

        Assert.Equal("Base prompt.", prompt);
    }

    [Fact]
    public void SkillPromptBuilder_NullBasePrompt_OnlyExpandedSkillBodies()
    {
        var indexedSkills = new List<SkillDefinition>
        {
            new()
            {
                Name = "test",
                Description = "Test skill",
                Instructions = "Do test things",
                Location = "/tmp"
            }
        };

        var prompt = SkillPromptBuilder.BuildPrompt(null, [], indexedSkills, indexedSkills);
        Assert.Contains("test", prompt);
        Assert.DoesNotContain("null", prompt);
    }
}
