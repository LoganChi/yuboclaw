namespace Yubo.AI.Claw.Tests;

public class SkillRequirementTests
{
    // ── 依赖检查：OS 门控 ──────────────────────────────────

    [Fact]
    public void SkillLoader_CheckRequirements_OsMismatch_SkillSkipped()
    {
        var tempDir = CreateSkillDir("linux-only", """
            ---
            name: linux-only
            description: Linux only skill
            metadata: {"openclaw":{"os":["linux"]}}
            ---
            Run on Linux.
            """);

        try
        {
            var skills = SkillLoader.LoadFromDirectory(tempDir);
            // 当前系统是 Windows，linux-only 应被跳过
            Assert.Empty(skills);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void SkillLoader_CheckRequirements_OsMatch_SkillLoaded()
    {
        var tempDir = CreateSkillDir("win32-skill", """
            ---
            name: win32-skill
            description: Windows only skill
            metadata: {"openclaw":{"os":["win32"]}}
            ---
            Run on Windows.
            """);

        try
        {
            var skills = SkillLoader.LoadFromDirectory(tempDir);
            Assert.Single(skills);
            Assert.Equal("win32-skill", skills[0].Name);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void SkillLoader_CheckRequirements_NoOsRestriction_SkillLoaded()
    {
        var tempDir = CreateSkillDir("any-os", """
            ---
            name: any-os
            description: Works everywhere
            ---
            Cross-platform.
            """);

        try
        {
            var skills = SkillLoader.LoadFromDirectory(tempDir);
            Assert.Single(skills);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    // ── 依赖检查：环境变量门控 ──────────────────────────────

    [Fact]
    public void SkillLoader_CheckRequirements_MissingEnvVar_SkillSkipped()
    {
        var envVar = "CLAW_TEST_MISSING_" + Guid.NewGuid().ToString("N");
        Assert.Null(Environment.GetEnvironmentVariable(envVar));

        var content = MakeEnvSkillContent("needs-env", "Needs an env var", envVar);
        var tempDir = CreateSkillDir("needs-env", content);

        try
        {
            var skills = SkillLoader.LoadFromDirectory(tempDir);
            Assert.Empty(skills);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void SkillLoader_CheckRequirements_EnvVarPresent_SkillLoaded()
    {
        var envVar = "CLAW_TEST_PRESENT_" + Guid.NewGuid().ToString("N");
        Environment.SetEnvironmentVariable(envVar, "test-value");
        try
        {
            var content = MakeEnvSkillContent("has-env", "Has env var", envVar);
            var tempDir = CreateSkillDir("has-env", content);

            try
            {
                var skills = SkillLoader.LoadFromDirectory(tempDir);
                Assert.Single(skills);
            }
            finally
            {
                Directory.Delete(tempDir, true);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(envVar, null);
        }
    }

    // ── 依赖检查：二进制依赖门控 ────────────────────────────

    [Fact]
    public void SkillLoader_CheckRequirements_MissingBinary_SkillSkipped()
    {
        var tempDir = CreateSkillDir("needs-fake-bin", """
            ---
            name: needs-fake-bin
            description: Needs a nonexistent binary
            metadata: {"openclaw":{"requireBins":["definitely_not_a_real_binary_xyz_123"]}}
            ---
            Needs a binary.
            """);

        try
        {
            var skills = SkillLoader.LoadFromDirectory(tempDir);
            Assert.Empty(skills);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    // ── 依赖检查：always 标志绕过所有门控 ────────────────────

    [Fact]
    public void SkillLoader_CheckRequirements_AlwaysFlag_BypassesOsGate()
    {
        var tempDir = CreateSkillDir("always-linux", """
            ---
            name: always-linux
            description: Always loads even though OS doesn't match
            metadata: {"openclaw":{"always":true,"os":["linux"]}}
            ---
            Always on.
            """);

        try
        {
            var skills = SkillLoader.LoadFromDirectory(tempDir);
            Assert.Single(skills);
            Assert.Equal("always-linux", skills[0].Name);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    // ── 辅助方法 ────────────────────────────────────────────

    private static string CreateSkillDir(string skillName, string skillContent)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"skill-test-{Guid.NewGuid():N}");
        var skillDir = Path.Combine(tempDir, skillName);
        Directory.CreateDirectory(skillDir);
        File.WriteAllText(Path.Combine(skillDir, "SKILL.md"), skillContent);
        return tempDir;
    }

    private static string MakeEnvSkillContent(string name, string description, string envVar)
    {
        return $"---\nname: {name}\ndescription: {description}\nmetadata: " +
               $"{{\"openclaw\":{{\"requireEnv\":[\"{envVar}\"]}}}}\n---\nContent.";
    }
}
