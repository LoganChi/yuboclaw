namespace Yubo.AI.Claw.Tests;

public class EditPatchTests
{
    // ── EditFileTool 测试 ──────────────────────────────────

    [Fact]
    public async Task EditFileTool_SingleReplace_ContentUpdated()
    {
        var tempFile = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(tempFile, "Hello World\nSecond Line");
            var config = new ToolingConfig { AllowedWriteRoots = ["*"] };
            var tool = new EditFileTool(config);

            var args = $$"""{"path":"{{tempFile.Replace("\\", "/")}}","old_text":"World","new_text":"Yubo"}""";
            var result = await tool.ExecuteAsync(args, CancellationToken.None);

            Assert.Contains("Replaced 1 occurrence", result);
            var content = await File.ReadAllTextAsync(tempFile);
            Assert.Equal("Hello Yubo\nSecond Line", content);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task EditFileTool_MultipleMatches_ReturnsError()
    {
        var tempFile = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(tempFile, "foo bar foo bar foo");
            var config = new ToolingConfig { AllowedWriteRoots = ["*"] };
            var tool = new EditFileTool(config);

            var args = $$"""{"path":"{{tempFile.Replace("\\", "/")}}","old_text":"foo","new_text":"baz"}""";
            var result = await tool.ExecuteAsync(args, CancellationToken.None);

            Assert.Contains("multiple times", result);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task EditFileTool_ReplaceAll_AllReplaced()
    {
        var tempFile = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(tempFile, "foo bar foo bar foo");
            var config = new ToolingConfig { AllowedWriteRoots = ["*"] };
            var tool = new EditFileTool(config);

            var args = $$"""{"path":"{{tempFile.Replace("\\", "/")}}","old_text":"foo","new_text":"baz","replace_all":true}""";
            var result = await tool.ExecuteAsync(args, CancellationToken.None);

            Assert.Contains("Replaced 3", result);
            var content = await File.ReadAllTextAsync(tempFile);
            Assert.Equal("baz bar baz bar baz", content);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task EditFileTool_OldTextNotFound_ReturnsError()
    {
        var tempFile = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(tempFile, "Hello World");
            var config = new ToolingConfig { AllowedWriteRoots = ["*"] };
            var tool = new EditFileTool(config);

            var args = $$"""{"path":"{{tempFile.Replace("\\", "/")}}","old_text":"NotExists","new_text":"X"}""";
            var result = await tool.ExecuteAsync(args, CancellationToken.None);

            Assert.Contains("not found", result);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task EditFileTool_FileNotFound_ReturnsError()
    {
        var config = new ToolingConfig { AllowedWriteRoots = ["*"] };
        var tool = new EditFileTool(config);

        var args = """{"path":"/nonexistent/file.txt","old_text":"a","new_text":"b"}""";
        var result = await tool.ExecuteAsync(args, CancellationToken.None);

        Assert.Contains("not found", result);
    }

    [Fact]
    public async Task EditFileTool_WriteNotAllowed_ReturnsError()
    {
        var tempFile = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(tempFile, "Hello World");
            var config = new ToolingConfig { AllowedWriteRoots = [] };
            var tool = new EditFileTool(config);

            var args = $$"""{"path":"{{tempFile.Replace("\\", "/")}}","old_text":"World","new_text":"X"}""";
            var result = await tool.ExecuteAsync(args, CancellationToken.None);

            Assert.Contains("denied", result);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    // ── ApplyPatchTool 测试 ────────────────────────────────

    [Fact]
    public async Task ApplyPatchTool_SingleHunk_PatchApplied()
    {
        var tempFile = Path.GetTempFileName();
        try
        {
            await File.WriteAllLinesAsync(tempFile, ["line1", "line2", "line3", "line4"]);
            var config = new ToolingConfig { AllowedWriteRoots = ["*"] };
            var tool = new ApplyPatchTool(config);

            var patch = "@@ -2,2 +2,2 @@\n-line2\n-line3\n+LINE2\n+LINE3";
            var args = BuildPatchArgs(tempFile, patch);
            var result = await tool.ExecuteAsync(args, CancellationToken.None);

            Assert.Contains("Applied 1 hunk", result);
            var lines = await File.ReadAllLinesAsync(tempFile);
            Assert.Equal("LINE2", lines[1]);
            Assert.Equal("LINE3", lines[2]);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task ApplyPatchTool_MultiHunk_AllApplied()
    {
        var tempFile = Path.GetTempFileName();
        try
        {
            await File.WriteAllLinesAsync(tempFile, ["aaa", "bbb", "ccc", "ddd", "eee", "fff"]);
            var config = new ToolingConfig { AllowedWriteRoots = ["*"] };
            var tool = new ApplyPatchTool(config);

            var patch = "@@ -1,1 +1,1 @@\n-aaa\n+AAA\n@@ -5,1 +5,1 @@\n-eee\n+EEE";
            var args = BuildPatchArgs(tempFile, patch);
            var result = await tool.ExecuteAsync(args, CancellationToken.None);

            Assert.Contains("Applied 2 hunk", result);
            var lines = await File.ReadAllLinesAsync(tempFile);
            Assert.Equal("AAA", lines[0]);
            Assert.Equal("EEE", lines[4]);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task ApplyPatchTool_LineMismatch_ReturnsError()
    {
        var tempFile = Path.GetTempFileName();
        try
        {
            await File.WriteAllLinesAsync(tempFile, ["line1", "line2", "line3"]);
            var config = new ToolingConfig { AllowedWriteRoots = ["*"] };
            var tool = new ApplyPatchTool(config);

            var patch = "@@ -2,1 +2,1 @@\n-WRONG\n+new";
            var args = BuildPatchArgs(tempFile, patch);
            var result = await tool.ExecuteAsync(args, CancellationToken.None);

            Assert.Contains("mismatch", result);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task ApplyPatchTool_FileNotFound_ReturnsError()
    {
        var config = new ToolingConfig { AllowedWriteRoots = ["*"] };
        var tool = new ApplyPatchTool(config);

        var patch = "@@ -1,1 +1,1 @@\n-a\n+b";
        var args = BuildPatchArgs("/nonexistent/file.txt", patch);
        var result = await tool.ExecuteAsync(args, CancellationToken.None);

        Assert.Contains("not found", result);
    }

    private static string BuildPatchArgs(string path, string patch)
    {
        var jsonPath = System.Text.Json.JsonSerializer.Serialize(path);
        var jsonPatch = System.Text.Json.JsonSerializer.Serialize(patch);
        return $"{{\"path\":{jsonPath},\"patch\":{jsonPatch}}}";
    }
}
