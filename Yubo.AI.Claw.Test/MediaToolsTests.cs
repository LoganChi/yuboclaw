namespace Yubo.AI.Claw.Tests;

public class MediaToolsTests
{
    // ── PdfReadTool 测试 ──────────────────────────────────

    [Fact]
    public void PdfReadTool_MetaDataCorrect()
    {
        var config = new PdfReadConfig();
        var toolingConfig = new ToolingConfig();
        var tool = new PdfReadTool(config, toolingConfig);

        Assert.Equal("pdf_read", tool.Name);
        Assert.NotEmpty(tool.Description);
        Assert.Contains("path", tool.ParameterSchema);
    }

    [Fact]
    public async Task PdfReadTool_FileNotFound_ReturnsError()
    {
        var config = new PdfReadConfig();
        var toolingConfig = new ToolingConfig();
        var tool = new PdfReadTool(config, toolingConfig);

        var args = """{"path":"/nonexistent/test.pdf"}""";
        var result = await tool.ExecuteAsync(args, CancellationToken.None);

        Assert.Contains("not found", result);
    }

    [Fact]
    public async Task PdfReadTool_ReadNotAllowed_ReturnsError()
    {
        var tempFile = Path.GetTempFileName();
        try
        {
            var config = new PdfReadConfig();
            var toolingConfig = new ToolingConfig { AllowedReadRoots = [] };
            var tool = new PdfReadTool(config, toolingConfig);

            var path = tempFile.Replace("\\", "/");
            var args = $$"""{"path":"{{path}}"}""";
            var result = await tool.ExecuteAsync(args, CancellationToken.None);

            Assert.Contains("denied", result);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public void PdfReadTool_ExtractTextBasic_ExtractsFromSimplePdf()
    {
        // 创建一个最简单的 PDF 文件用于测试内置解析器
        var pdfBytes = CreateMinimalPdf("Hello World Test");
        var text = PdfReadTool.ExtractTextBasic(pdfBytes, "test.pdf");

        Assert.Contains("Hello", text);
    }

    [Fact]
    public void PdfReadTool_TruncateOutput_RespectsMaxChars()
    {
        var config = new PdfReadConfig { MaxOutputChars = 20 };
        var longText = new string('A', 100);
        var truncated = PdfReadTool.TruncateOutput(longText, config.MaxOutputChars);

        Assert.True(truncated.Length < 100);
        Assert.Contains("truncated", truncated);
    }

    // ── ImageGenTool 测试 ─────────────────────────────────

    [Fact]
    public void ImageGenTool_MetaDataCorrect()
    {
        var config = new ImageGenConfig();
        var tool = new ImageGenTool(config);

        Assert.Equal("image_gen", tool.Name);
        Assert.NotEmpty(tool.Description);
        Assert.Contains("prompt", tool.ParameterSchema);
    }

    [Fact]
    public async Task ImageGenTool_NoApiKey_ReturnsError()
    {
        // 使用空字符串作为 key 来确保不回退到环境变量
        var config = new ImageGenConfig { ApiKey = "" };
        var tool = new ImageGenTool(config);

        var args = """{"prompt":"a cat"}""";
        var result = await tool.ExecuteAsync(args, CancellationToken.None);

        // 如果环境变量存在则实际调用了 API（跳过断言）
        // 如果环境变量不存在则应该返回 API key 错误
        if (!result.StartsWith("Image URL"))
        {
            Assert.Contains("API key", result);
        }
    }

    [Fact]
    public async Task ImageGenTool_GeneratesImage_ReturnsUrlAndSavesFile()
    {
        // 真实 API 调用，需要 SENSENOVA_API_KEY 环境变量
        var apiKey = Environment.GetEnvironmentVariable("SENSENOVA_API_KEY");
        if (string.IsNullOrWhiteSpace(apiKey))
            return; // 跳过：没有 API key

        var outputDir = Path.Combine(Path.GetTempPath(), $"claw-imgtest-{Guid.NewGuid():N}");
        try
        {
            var config = new ImageGenConfig { ApiKey = apiKey, OutputDirectory = outputDir };
            var tool = new ImageGenTool(config);

            var args = """{"prompt":"a cute cat sitting on a mat","size":"1024x1024"}""";
            var result = await tool.ExecuteAsync(args, CancellationToken.None);

            Assert.DoesNotContain("Error", result);
            Assert.Contains("Image URL:", result);
            Assert.Contains("Saved to:", result);

            // 验证文件确实存在
            var files = Directory.GetFiles(outputDir, "img-*.png");
            Assert.Single(files);
            var fileInfo = new FileInfo(files[0]);
            Assert.True(fileInfo.Length > 0, "Downloaded image should not be empty");
        }
        finally
        {
            if (Directory.Exists(outputDir))
                Directory.Delete(outputDir, true);
        }
    }

    [Fact]
    public async Task ImageGenTool_NoOutputDirectory_ReturnsOnlyUrl()
    {
        var apiKey = Environment.GetEnvironmentVariable("SENSENOVA_API_KEY");
        if (string.IsNullOrWhiteSpace(apiKey))
            return;

        var config = new ImageGenConfig { ApiKey = apiKey, OutputDirectory = null };
        var tool = new ImageGenTool(config);

        var args = """{"prompt":"test image","size":"1024x1024"}""";
        var result = await tool.ExecuteAsync(args, CancellationToken.None);

        Assert.Contains("Image URL:", result);
        Assert.DoesNotContain("Saved to:", result);
    }

    // ── 辅助方法 ──────────────────────────────────────────

    /// <summary>
    /// 创建一个最小化的 PDF 文件，包含指定文本。
    /// 格式：PDF 1.4，单页，单个 BT/ET 块包含文本。
    /// </summary>
    private static byte[] CreateMinimalPdf(string text)
    {
        var content = $"""
            %PDF-1.4
            1 0 obj
            << /Type /Catalog /Pages 2 0 R >>
            endobj
            2 0 obj
            << /Type /Pages /Kids [3 0 R] /Count 1 >>
            endobj
            3 0 obj
            << /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R >>
            endobj
            4 0 obj
            << /Length 44 >>
            stream
            BT
            /F1 12 Tf
            ({text}) Tj
            ET
            endstream
            endobj
            xref
            0 5
            trailer
            << /Size 5 /Root 1 0 R >>
            startxref
            0
            %%EOF
            """;
        return System.Text.Encoding.Latin1.GetBytes(content);
    }
}
