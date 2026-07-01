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
    private const string CliCommand = "lark-cli";
    private const string CliArgsPrefix = "";

    public string Name => "feishu_cli";
    public string Description =>
        "Operate Feishu/Lark cloud documents, spreadsheets, wiki, and file sharing via CLI. " +
        "Actions: search_docs, read_doc, create_doc, update_doc, create_markdown, " +
        "insert_media, read_sheet, search_wiki, upload_file. " +
        "For reports, use create_doc to create a cloud document, then insert_media to add images. " +
        "To deliver generated files (PPTX, PDF, etc.), use upload_file to upload to Drive and get a shareable link.";

    public string ParameterSchema => """
        {
            "type": "object",
            "properties": {
                "action": {
                    "type": "string",
                    "enum": ["search_docs", "read_doc", "create_doc", "update_doc", "create_markdown", "insert_media", "read_sheet", "search_wiki", "upload_file"],
                    "description": "The operation to perform"
                },
                "query": { "type": "string", "description": "Search keyword for search_docs / search_wiki" },
                "document_id": { "type": "string", "description": "Document ID or URL for read_doc / update_doc / insert_media" },
                "title": { "type": "string", "description": "Document title for create_doc" },
                "content": { "type": "string", "description": "Markdown content for create_doc / update_doc / create_markdown" },
                "folder_token": { "type": "string", "description": "Parent folder token (optional, defaults to root)" },
                "file_name": { "type": "string", "description": "File name for create_markdown (must end with .md)" },
                "file_path": { "type": "string", "description": "Local image file path for insert_media" },
                "image_width": { "type": "integer", "description": "Display width in pixels for insert_media" },
                "image_height": { "type": "integer", "description": "Display height in pixels for insert_media" },
                "caption": { "type": "string", "description": "Image caption for insert_media" },
                "selection": { "type": "string", "description": "Text to match in document for positioning insert_media. Use 'start...end' to disambiguate. Image is inserted after the matched block." },
                "align": { "type": "string", "enum": ["left", "center", "right"], "description": "Image alignment for insert_media (default: center)" },
                "sheet_token": { "type": "string", "description": "Spreadsheet token for read_sheet" },
                "sheet_id": { "type": "string", "description": "Sheet ID within spreadsheet" },
                "range": { "type": "string", "description": "Cell range for read_sheet, e.g. 'A1:C10'" },
                "max_results": { "type": "integer", "description": "Max items for search actions (default: 10)" },
                "format": { "type": "string", "enum": ["json", "pretty"], "description": "Output format (default: json)" },
                "folder_token": { "type": "string", "description": "Target folder token for upload_file (optional, defaults to Drive root)" }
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
            "create_doc" => await RunWithStdinRetryAsync(BuildCreateDocBaseArgs(root), WrapContentWithTitle(root.GetString("content"), root), ct),
            "update_doc" => await RunWithStdinRetryAsync(BuildUpdateDocBaseArgs(root), root.GetString("content"), ct),
            "create_markdown" => await RunWithStdinRetryAsync(BuildCreateMarkdownBaseArgs(root), root.GetString("content"), ct),
            "insert_media" => await RunInsertMediaAsync(root, ct),
            "read_sheet" => await RunCliAsync(BuildReadSheetArgs(root), ct),
            "search_wiki" => await RunCliAsync(BuildSearchWikiArgs(root), ct),
            "upload_file" => await RunUploadFileAsync(root, ct),
            _ => ToolJson.Error($"Unknown action '{action}'. Supported: search_docs, read_doc, create_doc, update_doc, create_markdown, insert_media, read_sheet, search_wiki, upload_file")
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

    /// <summary>create_doc 的基础参数（v2 API：标题嵌入 content，用 --doc-format markdown）</summary>
    private static string BuildCreateDocBaseArgs(JsonElement root)
    {
        var title = root.GetString("title") ?? "Untitled";
        var folderToken = root.GetString("folder_token");

        var sb = new StringBuilder();
        sb.Append($"docs +create --doc-format markdown --as user");
        if (!string.IsNullOrEmpty(folderToken))
            sb.Append($" --parent-token {EscapeArg(folderToken)}");

        // v2 API 不再支持 --title，标题通过 <title> 标签嵌入 content
        // 这里返回 base args，标题在 RunWithStdinRetryAsync 中拼入 content
        return sb.ToString();
    }

    /// <summary>将标题包装为 v2 格式的 content（在 markdown 前加 title 标签）</summary>
    private static string? WrapContentWithTitle(string? content, JsonElement root)
    {
        var title = root.GetString("title") ?? "Untitled";
        // v2 API: 标题放在 <title> 标签里，紧接 markdown 正文
        var titleBlock = $"<title>{title}</title>\n\n";
        return string.IsNullOrEmpty(content) ? titleBlock.TrimEnd() : titleBlock + content;
    }

    /// <summary>update_doc 的基础参数</summary>
    private static string BuildUpdateDocBaseArgs(JsonElement root)
    {
        var docId = root.GetString("document_id") ?? "";
        return $"docs +update --doc {EscapeArg(docId)} --doc-format markdown --as user";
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
            sb.Append($" --parent-token {EscapeArg(folderToken)}");
        sb.Append($" --as user --format {format}");
        return sb.ToString();
    }

    /// <summary>insert_media：将本地图片插入飞书文档。支持通过 selection 定位到指定段落后面。</summary>
    private static async Task<string> RunInsertMediaAsync(JsonElement root, CancellationToken ct)
    {
        var docId = root.GetString("document_id") ?? "";
        var filePath = root.GetString("file_path") ?? "";
        var width = root.GetInt("image_width");
        var height = root.GetInt("image_height");
        var caption = root.GetString("caption");
        var selection = root.GetString("selection");
        var align = root.GetString("align");

        // 防御：LLM 偶尔会把图片 URL（https://...）当成本地 file_path 传入，
        // Path.GetDirectoryName 会把 "https:" 解析成 "s:" 盘符，得到非法目录。
        // 这里直接拦截，避免在错误的工作目录上反复重试。
        if (Uri.IsWellFormedUriString(filePath, UriKind.Absolute)
            && (filePath.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || filePath.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
        {
            return ToolJson.Serialize(new
            {
                ok = false,
                error = $"file_path 必须是本地路径，但收到 URL：{filePath}。请先 download 到本地，或使用 image_gen 工具生成的本地路径。"
            });
        }

        if (!File.Exists(filePath))
            return ToolJson.Error($"Image file not found: {filePath}");

        // lark CLI 要求相对路径，所以切到图片目录
        var dir = Path.GetDirectoryName(filePath);
        var fileName = Path.GetFileName(filePath);
        if (string.IsNullOrEmpty(dir)) dir = ".";
        var relativeFile = $"./{fileName}";

        var sb = new StringBuilder();
        sb.Append($"docs +media-insert --doc {EscapeArg(docId)} --file \"{EscapeArg(relativeFile)}\" --type image --as user");
        if (width.HasValue)
            sb.Append($" --width {width.Value}");
        if (height.HasValue)
            sb.Append($" --height {height.Value}");
        if (!string.IsNullOrEmpty(caption))
            sb.Append($" --caption \"{EscapeArg(caption)}\"");
        if (!string.IsNullOrEmpty(selection))
            sb.Append($" --selection-with-ellipsis \"{EscapeArg(selection)}\"");
        if (!string.IsNullOrEmpty(align))
            sb.Append($" --align {align}");

        return await RunCliAsync(sb.ToString(), ct, workingDirectory: dir, maxRetries: MaxRetries);
    }

    /// <summary>upload_file：上传本地文件到飞书云盘，返回文件链接。</summary>
    private static async Task<string> RunUploadFileAsync(JsonElement root, CancellationToken ct)
    {
        var filePath = root.GetString("file_path") ?? "";
        var folderToken = root.GetString("folder_token");

        if (string.IsNullOrWhiteSpace(filePath))
            return ToolJson.Error("file_path is required for upload_file.");
        if (!File.Exists(filePath))
            return ToolJson.Error($"File not found: {filePath}");

        // lark CLI 要求 cwd-relative path（absolute paths and .. are rejected）
        var dir = Path.GetDirectoryName(filePath);
        var fileName = Path.GetFileName(filePath);
        if (string.IsNullOrEmpty(dir)) dir = ".";
        var relativeFile = $"./{fileName}";

        var sb = new StringBuilder();
        sb.Append($"drive +upload --file \"{EscapeArg(relativeFile)}\"");
        if (!string.IsNullOrEmpty(folderToken))
            sb.Append($" --folder-token {EscapeArg(folderToken)}");
        sb.Append(" --as user");

        return await RunCliAsync(sb.ToString(), ct, workingDirectory: dir, maxRetries: MaxRetries);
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

    private const int CliTimeoutSeconds = 60;
    private const int MaxRetries = 3;

    /// <summary>直接执行 CLI 命令（无内容输入），支持重试</summary>
    private static async Task<string> RunCliAsync(string args, CancellationToken ct, string? workingDirectory = null, int maxRetries = 1)
    {
        for (var attempt = 1; attempt <= maxRetries; attempt++)
        {
            var result = await RunCliInternalAsync(args, workingDirectory, stdinContent: null, ct);

            // 成功或外部取消时直接返回
            if (!IsRetryableError(result) || ct.IsCancellationRequested || attempt >= maxRetries)
                return result;

            Console.WriteLine($"[FeishuCliTool] 第 {attempt} 次失败，{(attempt < maxRetries ? $"{1000 * attempt}ms 后重试" : "已达重试上限")}");
            await Task.Delay(1000 * attempt, ct);
        }

        // 不会到这里，但编译器需要
        return ToolJson.Error("Unexpected retry loop exit.");
    }

    /// <summary>判断 CLI 返回结果是否可重试（超时或网络错误）</summary>
    private static bool IsRetryableError(string result)
        => result.Contains("timed out") || result.Contains("ETIMEDOUT") || result.Contains("ECONNRESET")
           || result.Contains("socket hang up") || result.Contains("fetch failed");

    /// <summary>执行 CLI 命令的核心实现，带超时保护</summary>
    private static async Task<string> RunCliInternalAsync(string args, string? workingDirectory, string? stdinContent, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(args))
            return ToolJson.Error("Failed to build CLI arguments.");

        // 直接调用 lark-cli 二进制（不再通过 npx，避免网络依赖）
        var fullArgs = $"{CliArgsPrefix} {args}".TrimStart();

        var psi = new ProcessStartInfo
        {
            FileName = CliCommand,
            Arguments = fullArgs,
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            // 默认是系统 ANSI（中文 Windows = GBK/CP936），lark-cli 输出 UTF-8 字节会被按 GBK
            // 解码 → 后端拿到的回执乱码。强制 UTF-8 对齐。
            // 注意：此处不重定向 stdin，不能设 StandardInputEncoding（会抛
            // InvalidOperationException: only supported when standard input is redirected）。
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        psi.Environment["LARK_CLI_NO_PROXY"] = "1";

        using var process = new Process { StartInfo = psi };
        process.Start();

        var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = process.StandardError.ReadToEndAsync(ct);

        // 超时保护：在 CancellationToken 基础上叠加超时
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(CliTimeoutSeconds));

        try
        {
            await process.WaitForExitAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // 超时触发（非外部取消），kill 整个进程树
            KillProcessTree(process);
            var stderr = await stderrTask;
            return ToolJson.Serialize(new
            {
                ok = false,
                error = $"CLI timed out after {CliTimeoutSeconds}s",
                detail = Truncate(stderr, 500)
            });
        }

        var stdout = await stdoutTask;
        var stderr2 = await stderrTask;

        if (process.ExitCode != 0)
            return ToolJson.Serialize(new
            {
                ok = false,
                exitCode = process.ExitCode,
                error = Truncate(stderr2, 1000),
                stdout = Truncate(stdout, 500)
            });

        return Truncate(stdout, 32000);
    }

    /// <summary>Kill 进程树（Windows 下需要递归杀子进程）</summary>
    private static void KillProcessTree(Process process)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                // taskkill /T 杀整个进程树，/F 强制
                using var killer = Process.Start(new ProcessStartInfo
                {
                    FileName = "taskkill",
                    Arguments = $"/PID {process.Id} /T /F",
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                });
                killer?.WaitForExit(3000);
            }
            else
            {
                process.Kill();
            }
        }
        catch
        {
            // kill 失败也不阻塞，进程退出时会自然释放
            try { process.Kill(); } catch { }
        }
    }

    /// <summary>
    /// 带重试的 stdin 写入。lark-cli 进程可能在接收大量内容时提前退出（管道断裂），
    /// 重试可以解决偶发性的进程崩溃问题。
    /// </summary>
    private static async Task<string> RunWithStdinRetryAsync(string baseArgs, string? content, CancellationToken ct)
    {
        for (var attempt = 1; attempt <= MaxRetries; attempt++)
        {
            try
            {
                return await RunWithStdinAsync(baseArgs, content, ct);
            }
            catch (IOException ex) when (attempt < MaxRetries && !ct.IsCancellationRequested)
            {
                Console.WriteLine($"[FeishuCliTool] stdin pipe broken (attempt {attempt}/{MaxRetries}): {ex.Message}");
                await Task.Delay(1000 * attempt, ct);
            }
        }

        // 最后一次不再捕获，让外层处理
        return await RunWithStdinAsync(baseArgs, content, ct);
    }

    /// <summary>
    /// 通过 stdin 将内容传递给 CLI（使用 - 参数）。
    /// 用于 create_doc / update_doc / create_markdown 等需要传递大段内容的操作。
    /// </summary>
    private static async Task<string> RunWithStdinAsync(string baseArgs, string? content, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(content))
            return await RunCliAsync(baseArgs, ct);

        // v2 API: docs 用 --content -（stdin），markdown 用 --content -
        var contentFlag = "--content -";

        var fullArgs = $"{CliArgsPrefix} {baseArgs} {contentFlag}";

        var psi = new ProcessStartInfo
        {
            FileName = CliCommand,
            Arguments = fullArgs,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            // 同 RunCliInternalAsync：默认 GBK 会让 stdin 写入与 stdout 读取双向乱码。
            StandardInputEncoding = Encoding.UTF8,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        psi.Environment["LARK_CLI_NO_PROXY"] = "1";

        using var process = new Process { StartInfo = psi };
        process.Start();

        // 写入内容到 stdin
        await process.StandardInput.WriteAsync(content.AsMemory(), ct);
        process.StandardInput.Close();

        var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = process.StandardError.ReadToEndAsync(ct);

        // 超时保护
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(CliTimeoutSeconds));

        try
        {
            await process.WaitForExitAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            KillProcessTree(process);
            var stderr = await stderrTask;
            return ToolJson.Serialize(new
            {
                ok = false,
                error = $"CLI timed out after {CliTimeoutSeconds}s",
                detail = Truncate(stderr, 500)
            });
        }

        var stdout = await stdoutTask;
        var stderr2 = await stderrTask;

        if (process.ExitCode != 0)
            return ToolJson.Serialize(new
            {
                ok = false,
                exitCode = process.ExitCode,
                error = Truncate(stderr2, 1000),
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
