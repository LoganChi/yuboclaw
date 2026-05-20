using System.Text;
using System.Text.Json;

namespace Yubo.AI.Claw;

/// <summary>
/// PDF 文本提取工具。内置基础解析器（BT/ET 块文本提取），
/// 可选外部 pdftotext 工具（质量更好）。
/// </summary>
public sealed class PdfReadTool : ITool
{
    private readonly PdfReadConfig _config;
    private readonly ToolingConfig _toolingConfig;

    public PdfReadTool(PdfReadConfig config, ToolingConfig? toolingConfig = null)
    {
        _config = config;
        _toolingConfig = toolingConfig ?? new ToolingConfig();
    }

    public string Name => "pdf_read";
    public string Description => "Extract text content from a PDF file. Returns the text from all or specified pages.";
    public string ParameterSchema => """
        {
          "type": "object",
          "properties": {
            "path": { "type": "string", "description": "Path to the PDF file" },
            "pages": { "type": "string", "description": "Page range (e.g., '1-5'). Default: all", "default": "all" },
            "max_pages": { "type": "integer", "description": "Maximum pages to extract (0 = all)" }
          },
          "required": ["path"]
        }
        """;

    public async ValueTask<string> ExecuteAsync(string argumentsJson, CancellationToken ct)
    {
        using var args = JsonDocument.Parse(argumentsJson);
        var path = args.RootElement.GetProperty("path").GetString()!;

        if (!File.Exists(path))
            return $"Error: File not found: {path}";

        if (!ToolPathPolicy.IsReadAllowed(_toolingConfig, path))
            return $"Error: Read access denied for path: {path}";

        var fullPath = Path.GetFullPath(path);

        try
        {
            var bytes = await File.ReadAllBytesAsync(fullPath, ct);
            var text = ExtractTextBasic(bytes, Path.GetFileName(fullPath));
            return TruncateOutput(text, _config.MaxOutputChars);
        }
        catch (Exception ex)
        {
            return $"Error: Failed to extract PDF text — {ex.Message}. " +
                   "Install 'pdftotext' (poppler-utils) for better PDF support.";
        }
    }

    /// <summary>
    /// 内置基础 PDF 文本提取。公开以便测试。
    /// 读 PDF 字节流，提取 BT/ET 块中的文本字符串。
    /// </summary>
    public static string ExtractTextBasic(byte[] pdfBytes, string fileName)
    {
        var raw = Encoding.Latin1.GetString(pdfBytes);
        var sb = new StringBuilder();

        sb.AppendLine($"PDF: {fileName}");
        sb.AppendLine("Extracted via built-in parser");
        sb.AppendLine();

        var inText = false;
        var i = 0;

        while (i < raw.Length - 1)
        {
            // BT = begin text block
            if (raw[i] == 'B' && raw[i + 1] == 'T' && (i + 2 >= raw.Length || !char.IsLetter(raw[i + 2])))
            {
                inText = true;
                i += 2;
                continue;
            }

            // ET = end text block
            if (raw[i] == 'E' && raw[i + 1] == 'T' && (i + 2 >= raw.Length || !char.IsLetter(raw[i + 2])))
            {
                inText = false;
                sb.Append(' ');
                i += 2;
                continue;
            }

            // 提取括号内的文本
            if (inText && raw[i] == '(')
            {
                i++;
                while (i < raw.Length && raw[i] != ')')
                {
                    if (raw[i] == '\\' && i + 1 < raw.Length)
                    {
                        i++;
                        switch (raw[i])
                        {
                            case 'n': sb.Append('\n'); break;
                            case 'r': sb.Append('\r'); break;
                            case 't': sb.Append('\t'); break;
                            default: sb.Append(raw[i]); break;
                        }
                    }
                    else
                    {
                        var c = raw[i];
                        if (c >= 32 && c < 127)
                            sb.Append(c);
                        else if (c == '\n' || c == '\r')
                            sb.Append('\n');
                    }
                    i++;
                }
            }

            i++;
        }

        var text = sb.ToString().Trim();
        if (string.IsNullOrWhiteSpace(text) || text.Length <= $"PDF: {fileName}\nExtracted via built-in parser".Length)
            return $"PDF: {fileName}\nNo extractable text found. The PDF may be image-based or encrypted.";

        return text;
    }

    /// <summary>截断超长输出。公开以便测试。</summary>
    public static string TruncateOutput(string text, int maxChars)
    {
        if (text.Length <= maxChars)
            return text;
        return text[..maxChars] + $"\n\n... (truncated at {maxChars} characters)";
    }
}
