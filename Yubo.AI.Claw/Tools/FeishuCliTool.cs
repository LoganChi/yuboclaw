using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Yubo.AI.Claw;

/// <summary>
/// 飞书 CLI 工具。通过 @larksuite/cli 调用飞书 API，支持个人版云文档操作。
/// 长内容（create_doc/update_doc）自动写入临时文件，通过 @file 语法传递。
/// 使用前需运行 lark-cli config init 和 lark-cli auth login 完成认证。
/// </summary>
public sealed class FeishuCliTool : ITool
{
    private const string CliCommand = "npx";
    private const string CliArgsPrefix = "@larksuite/cli";

    public string Name => "feishu_cli";
    public string Description =>
        "Operate Feishu/Lark cloud documents, spreadsheets, wiki via CLI. " +
        "Actions: search_docs, read_doc, create_doc, update_doc, create_markdown, " +
        "read_sheet, search_wiki. " +
        "For reports, use create_doc with markdown content to create a cloud document and get a URL.";

    public string ParameterSchema => """
        {
            "type": "object",
            "properties": {
                "action": {
                    "type": "string",
                    "enum": ["search_docs", "read_doc", "create_doc", "update_doc", "create_markdown", "read_sheet", "search_wiki"],
                    "description": "The operation to perform"
                },
                "query": { "type": "string", "description": "Search keyword for search_docs / search_wiki" },
                "document_id": { "type": "string", "description": "Document ID or URL for read_doc / update_doc" },
                "title": { "type": "string", "description": "Document title for create_doc" },
                "content": { "type": "string", "description": "Markdown content for create_doc / update_doc / create_markdown" },
                "folder_token": { "type": "string", "description": "Parent folder token (optional, defaults to root)" },
                "file_name": { "type": "string", "description": "File name for create_markdown (must end with .md)" },
                "sheet_token": { "type": "string", "description": "Spreadsheet token for read_sheet" },
                "sheet_id": { "type": "string", "description": "Sheet ID within spreadsheet" },
                "range": { "type": "string", "description": "Cell range for read_sheet, e.g. 'A1:C10'" },
                "max_results": { "type": "integer", "description": "Max items for search actions (default: 10)" },
                "format": { "type": "string", "enum": ["json", "pretty"], "description": "Output format (default: json)" }
            },
            "required": ["action"]
        }
        """;

    public async ValueTask<string> ExecuteAsync(string argumentsJson, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
        var root = doc.RootElement;
        var action = root.GetString("action") ?? "";

        return action switch
        {
            "search_docs" => await RunCliAsync(BuildSearchDocsArgs(root), ct),
            "read_doc" => await RunCliAsync(BuildReadDocArgs(root), ct),
            "create_doc" => await RunWithStdinAsync(BuildCreateDocBaseArgs(root), root.GetString("content"), ct),
            "update_doc" => await RunWithStdinAsync(BuildUpdateDocBaseArgs(root), root.GetString("content"), ct),
            "create_markdown" => await RunWithStdinAsync(BuildCreateMarkdownBaseArgs(root), root.GetString("content"), ct),
            "read_sheet" => await RunCliAsync(BuildReadSheetArgs(root), ct),
            "search_wiki" => await RunCliAsync(BuildSearchWikiArgs(root), ct),
            _ => ToolJson.Error($"Unknown action '{action}'. Supported: search_docs, read_doc, create_doc, update_doc, create_markdown, read_sheet, search_wiki")
        };
    }

    // ── 参数构建 ──────────────────────────────────────────

    private static string BuildSearchDocsArgs(JsonElement root)
    {
        var query = root.GetString("query") ?? "";
        var maxResults = root.GetInt("max_results") ?? 10;
        var format = root.GetString("format") ?? "json";
        return $"docs +search --query \"{EscapeArg(query)}\" --page-size {maxResults} --as user --format {format}";
    }

    private static string BuildReadDocArgs(JsonElement root)
    {
        var docId = root.GetString("document_id") ?? "";
        var format = root.GetString("format") ?? "json";
        return $"docs +fetch --doc {EscapeArg(docId)} --as user --format {format}";
    }

    /// <summary>create_doc 的基础参数（不含 content，content 通过临时文件传递）</summary>
    private static string BuildCreateDocBaseArgs(JsonElement root)
    {
        var title = root.GetString("title") ?? "Untitled";
        var folderToken = root.GetString("folder_token");

        var sb = new StringBuilder();
        sb.Append($"docs +create --title \"{EscapeArg(title)}\"");
        if (!string.IsNullOrEmpty(folderToken))
            sb.Append($" --folder-token {EscapeArg(folderToken)}");
        sb.Append(" --as user");
        return sb.ToString();
    }

    /// <summary>update_doc 的基础参数</summary>
    private static string BuildUpdateDocBaseArgs(JsonElement root)
    {
        var docId = root.GetString("document_id") ?? "";
        return $"docs +update --doc {EscapeArg(docId)} --as user";
    }

    /// <summary>create_markdown 的基础参数</summary>
    private static string BuildCreateMarkdownBaseArgs(JsonElement root)
    {
        var fileName = root.GetString("file_name") ?? "report.md";
        if (!fileName.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            fileName += ".md";
        var folderToken = root.GetString("folder_token");
        var format = root.GetString("format") ?? "json";

        var sb = new StringBuilder();
        sb.Append($"markdown +create --name \"{EscapeArg(fileName)}\"");
        if (!string.IsNullOrEmpty(folderToken))
            sb.Append($" --folder-token {EscapeArg(folderToken)}");
        sb.Append($" --as user --format {format}");
        return sb.ToString();
    }

    private static string BuildReadSheetArgs(JsonElement root)
    {
        var sheetToken = root.GetString("sheet_token") ?? "";
        var sheetId = root.GetString("sheet_id");
        var range_ = root.GetString("range");
        var format = root.GetString("format") ?? "json";

        var sb = new StringBuilder();
        sb.Append($"sheets read --sheet-token {EscapeArg(sheetToken)}");
        if (!string.IsNullOrEmpty(sheetId))
            sb.Append($" --sheet-id {EscapeArg(sheetId)}");
        if (!string.IsNullOrEmpty(range_))
            sb.Append($" --range {EscapeArg(range_)}");
        sb.Append($" --as user --format {format}");
        return sb.ToString();
    }

    private static string BuildSearchWikiArgs(JsonElement root)
    {
        var query = root.GetString("query") ?? "";
        var maxResults = root.GetInt("max_results") ?? 10;
        var format = root.GetString("format") ?? "json";
        return $"wiki search --query \"{EscapeArg(query)}\" --page-size {maxResults} --as user --format {format}";
    }

    // ── CLI 执行 ──────────────────────────────────────────

    /// <summary>直接执行 CLI 命令（无内容输入）</summary>
    private static async Task<string> RunCliAsync(string args, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(args))
            return ToolJson.Error("Failed to build CLI arguments.");

        // Windows 下通过 cmd.exe 执行 npx，确保能找到 PATH 中的 npx
        var fullArgs = $"{CliArgsPrefix} {args}";

        ProcessStartInfo psi = OperatingSystem.IsWindows()
            ? new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c npx {fullArgs}",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            }
            : new ProcessStartInfo
            {
                FileName = CliCommand,
                Arguments = fullArgs,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };

        psi.Environment["LARK_CLI_NO_PROXY"] = "1";

        using var process = new Process { StartInfo = psi };
        process.Start();

        var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = process.StandardError.ReadToEndAsync(ct);

        await process.WaitForExitAsync(ct);

        var stdout = await stdoutTask;
        var stderr = await stderrTask;

        if (process.ExitCode != 0)
            return ToolJson.Serialize(new
            {
                ok = false,
                exitCode = process.ExitCode,
                error = Truncate(stderr, 1000),
                stdout = Truncate(stdout, 500)
            });

        return Truncate(stdout, 32000);
    }

    /// <summary>
    /// 通过 stdin 将内容传递给 CLI（使用 - 参数）。
    /// 用于 create_doc / update_doc / create_markdown 等需要传递大段内容的操作。
    /// </summary>
    private static async Task<string> RunWithStdinAsync(string baseArgs, string? content, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(content))
            return await RunCliAsync(baseArgs, ct);

        // 根据命令类型选择正确的参数名：docs 用 --markdown，markdown 用 --content
        var contentFlag = baseArgs.Contains("docs +create") || baseArgs.Contains("docs +update")
            ? "--markdown -"
            : "--content -";

        var fullArgs = $"{CliArgsPrefix} {baseArgs} {contentFlag}";

        ProcessStartInfo psi = OperatingSystem.IsWindows()
            ? new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c npx {fullArgs}",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            }
            : new ProcessStartInfo
            {
                FileName = CliCommand,
                Arguments = fullArgs,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };

        psi.Environment["LARK_CLI_NO_PROXY"] = "1";

        using var process = new Process { StartInfo = psi };
        process.Start();

        // 写入内容到 stdin
        await process.StandardInput.WriteAsync(content.AsMemory(), ct);
        process.StandardInput.Close();

        var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = process.StandardError.ReadToEndAsync(ct);

        await process.WaitForExitAsync(ct);

        var stdout = await stdoutTask;
        var stderr = await stderrTask;

        if (process.ExitCode != 0)
            return ToolJson.Serialize(new
            {
                ok = false,
                exitCode = process.ExitCode,
                error = Truncate(stderr, 1000),
                stdout = Truncate(stdout, 500)
            });

        return Truncate(stdout, 32000);
    }

    // ── 辅助 ──────────────────────────────────────────────

    private static string EscapeArg(string value)
        => value.Replace("\"", "\\\"");

    private static string Truncate(string value, int maxLength)
        => value.Length <= maxLength ? value : value[..maxLength] + "...(truncated)";
}
