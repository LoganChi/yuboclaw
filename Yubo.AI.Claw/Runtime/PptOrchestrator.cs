using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;

namespace Yubo.AI.Claw;

/// <summary>
/// PPT 生成确定性管线。4 个 Phase：读文档 → 分段提炼 → 生成脚本 → 执行上传。
/// 代码控制流程和工具调用，LLM 只负责提炼内容要点和生成 pptxgenjs 脚本。
/// </summary>
public sealed class PptOrchestrator
{
    private readonly IChatClient _chatClient;
    private readonly IReadOnlyList<ITool> _allTools;
    private readonly IReadOnlyList<SkillDefinition> _allSkills;
    private readonly string? _baseSystemPrompt;
    private readonly CompactionPolicy? _compactionPolicy;
    private readonly int? _maxHistoryTurns;
    private readonly IActiveTaskTracker? _taskTracker;

    private const int SectionMaxLength = 3000;
    private const int CondenseBatchLimit = 6000; // LLM 提炼批次上限（比 SectionMaxLength 大，允许多段合批）
    private const int SkipCondenseThreshold = 8000; // 短文档直接跳过提炼，原文给 Phase 3
    private const string TempDir = "C:/Users/12914/AppData/Local/Temp/ppt-output";

    public PptOrchestrator(
        IChatClient chatClient,
        IReadOnlyList<ITool> allTools,
        IReadOnlyList<SkillDefinition> allSkills,
        string? baseSystemPrompt = null,
        CompactionPolicy? compactionPolicy = null,
        int? maxHistoryTurns = null,
        IActiveTaskTracker? taskTracker = null)
    {
        _chatClient = chatClient;
        _allTools = allTools;
        _allSkills = allSkills;
        _baseSystemPrompt = baseSystemPrompt;
        _compactionPolicy = compactionPolicy;
        _maxHistoryTurns = maxHistoryTurns;
        _taskTracker = taskTracker;
    }

    public async Task<PptResult> RunAsync(
        Session session,
        string userMessage,
        string? documentId,
        RolloutWriter? rolloutWriter,
        IReadOnlyList<IToolHook> externalHooks,
        CancellationToken ct,
        string? directContent = null)
    {
        // 标记 Busy —— 防止 SleepOrganizer 在长任务执行期间误判为空闲
        using var busy = _taskTracker?.BeginBusy();

        var state = new PptPhaseState();

        try
        {
            // ── Phase 1: 读取文档 + 结构分段 ──────────────────
            Console.WriteLine("[PptOrchestrator] === Phase 1/4: Read & Split ===");

            List<DocumentSection> sections;
            if (!string.IsNullOrWhiteSpace(directContent))
            {
                // 直接内容模式：跳过文档读取，把传入文本当作"文档"分段
                Console.WriteLine($"[PptOrchestrator]   直接内容模式 ({directContent.Length} 字)，跳过文档读取");
                sections = SplitByHeadings(directContent);
                state.DocumentTitle = ExtractDirectContentTitle(userMessage);
            }
            else
            {
                if (string.IsNullOrEmpty(documentId))
                {
                    // 先从用户消息中提取 document_id（URL 或纯 ID）
                    documentId = ExtractDocumentId(userMessage);
                }

                if (string.IsNullOrEmpty(documentId))
                {
                    // 没有 URL，尝试用文档名称搜索
                    var docName = ExtractDocumentName(userMessage);
                    if (!string.IsNullOrEmpty(docName))
                    {
                        Console.WriteLine($"[PptOrchestrator]   未找到URL，搜索文档: {docName}");
                        documentId = await SearchDocumentByNameAsync(docName, ct);
                    }
                }

                if (string.IsNullOrEmpty(documentId))
                {
                    return PptResult.Failed("未找到文档链接，请提供飞书文档 URL 或文档名称。");
                }

                state.DocumentId = documentId;
                sections = await ReadAndSplitDocAsync(documentId, ct);
                state.DocumentTitle = sections.FirstOrDefault()?.Title ?? "PPT";
            }

            state.Sections = sections;

            Console.WriteLine($"[PptOrchestrator]   文档分段完成: {sections.Count} 段, 总长 {sections.Sum(s => s.Content.Length)} 字");

            // ── Phase 2: 分段提炼内容（map-reduce） ───────────
            Console.WriteLine("[PptOrchestrator] === Phase 2/4: Condense (map-reduce) ===");
            var outline = await CondenseSectionsAsync(session, sections, rolloutWriter, ct);
            state.CondensedOutline = outline;

            if (string.IsNullOrWhiteSpace(outline))
            {
                return PptResult.Failed("内容提炼失败，无法生成 PPT 大纲。");
            }

            Console.WriteLine($"[PptOrchestrator]   大纲提炼完成: {outline.Length} 字");

            // ── Phase 3: 生成 PPT 脚本 ────────────────────────
            Console.WriteLine("[PptOrchestrator] === Phase 3/4: Generate Script ===");
            var script = await GeneratePptScriptAsync(session, outline, state.DocumentTitle, rolloutWriter, ct);
            state.PptScriptContent = script;

            if (string.IsNullOrWhiteSpace(script))
            {
                return PptResult.Failed("PPT 脚本生成失败。");
            }

            Console.WriteLine($"[PptOrchestrator]   脚本生成完成: {script.Length} 字");

            // ── Phase 4: 执行 + 上传 ──────────────────────────
            Console.WriteLine("[PptOrchestrator] === Phase 4/4: Execute & Upload ===");
            var safeName = SanitizeFileName(state.DocumentTitle);
            var (filePath, fileUrl) = await ExecuteAndUploadAsync(script, safeName, ct);
            state.PptFilePath = filePath;
            state.PptFileUrl = fileUrl;

            // 执行回执：URL/路径 + 状态。作为 LLM 总结超时/失败时的降级 fallback。
            var receipt = fileUrl != null
                ? $"📊 {state.DocumentTitle}.pptx\n🔗 {fileUrl}\n📌 PPT 已生成并上传到飞书云盘。"
                : filePath != null
                    ? $"📊 {state.DocumentTitle}.pptx\n📁 {filePath}\n📌 PPT 已生成，上传失败。"
                    : $"📊 {state.DocumentTitle}\n📌 PPT 脚本已生成但执行失败。";

            // 最后一棒：LLM 基于用户诉求 + 生成脚本写自然语言总结。
            // 设计原则见 FeishuWebhook：不管走哪条路径，最后一步必须是 LLM 写的人话总结。
            // 带 30s 超时降级，避免 GLM-5.1 长 context 下 hang 导致最终无回复。
            Console.WriteLine("[PptOrchestrator] === 自然语言总结 ===");
            var summary = await BuildNaturalLanguageSummaryAsync(
                userMessage, state.DocumentTitle ?? "PPT", script, fileUrl, receipt, ct);

            return new PptResult
            {
                Success = true,
                Summary = summary,
                PptFilePath = filePath,
                PptFileUrl = fileUrl
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Console.WriteLine($"[PptOrchestrator] 管线异常: {ex.Message}");

            if (!string.IsNullOrEmpty(state.PptFilePath))
            {
                return new PptResult
                {
                    Success = true,
                    Summary = $"📊 {state.DocumentTitle ?? "PPT"}.pptx\n📁 {state.PptFilePath}\n📌 PPT 已生成，上传可能不完整。",
                    PptFilePath = state.PptFilePath
                };
            }

            return PptResult.Failed(ex.Message);
        }
    }

    // ── Phase 1: 读取文档 + 结构分段（纯代码） ─────────────

    private async Task<List<DocumentSection>> ReadAndSplitDocAsync(string documentId, CancellationToken ct)
    {
        var feishuTool = _allTools.FirstOrDefault(t => t.Name == "feishu_cli");
        if (feishuTool is null)
            return [new DocumentSection { Title = "文档", Content = "(feishu_cli 工具不可用)" }];

        var readArgs = JsonSerializer.Serialize(new Dictionary<string, string?>
        {
            ["action"] = "read_doc",
            ["document_id"] = documentId,
            ["format"] = "pretty"
        });

        var readResult = await feishuTool.ExecuteAsync(readArgs, ct);
        Console.WriteLine($"[PptOrchestrator]   read_doc 返回: {Truncate(readResult, 200)}");

        // 提取文档内容
        var content = ExtractDocContent(readResult);
        if (string.IsNullOrWhiteSpace(content))
            return [new DocumentSection { Title = "文档", Content = "（文档内容为空）" }];

        // 按标题分段
        return SplitByHeadings(content);
    }

    // ── Phase 2: 分段提炼（LLM map-reduce） ─────────────────

    private async Task<string> CondenseSectionsAsync(
        Session session, List<DocumentSection> sections,
        RolloutWriter? rolloutWriter, CancellationToken ct)
    {
        var totalLength = sections.Sum(s => s.Content.Length);

        // 短文档：直接拼原文，跳过提炼
        if (totalLength <= SkipCondenseThreshold)
        {
            Console.WriteLine($"[PptOrchestrator]   短文档 ({totalLength} 字)，跳过提炼，原文直传");
            return string.Join("\n\n", sections.Select(s => $"## {s.Title}\n{s.Content}"));
        }

        // 中等文档：一次提炼
        if (totalLength <= CondenseBatchLimit)
        {
            return await CondenseBatchAsync(session, sections, rolloutWriter, ct);
        }

        // 长文档：分批 map-reduce
        Console.WriteLine($"[PptOrchestrator]   长文档 ({totalLength} 字)，开始分批提炼...");
        var batches = SplitIntoBatches(sections, CondenseBatchLimit);
        var batchResults = new List<string>();

        for (var i = 0; i < batches.Count; i++)
        {
            Console.WriteLine($"[PptOrchestrator]   提炼批次 {i + 1}/{batches.Count}");
            var result = await CondenseBatchAsync(session, batches[i], rolloutWriter, ct);
            if (!string.IsNullOrWhiteSpace(result))
                batchResults.Add(result);
        }

        // 第二轮 reduce 会把多批结果塞进 1 个 section，触发 condense prompt「每段 200-400 字」
        // 把所有内容压缩成 100 多字的概述 —— 直接拼接保留每批的详细要点
        return string.Join("\n\n---\n\n", batchResults);
    }

    private async Task<string> CondenseBatchAsync(
        Session session, List<DocumentSection> batch,
        RolloutWriter? rolloutWriter, CancellationToken ct)
    {
        var sectionsText = new StringBuilder();
        for (var i = 0; i < batch.Count; i++)
        {
            sectionsText.AppendLine($"\n### 第 {i + 1} 段: {batch[i].Title}");
            sectionsText.AppendLine(batch[i].Content);
        }

        // 当用户请求命中主题专用 skill（如股票/行情）时，注入 skill 正文并暴露 web_fetch，
        // 让 LLM 整理大纲时按 skill 指引调用实时数据接口（如腾讯 qt.gtimg.cn）补充文档内容。
        // 不命中任何 skill 时保持原行为：空 tools、单次输出，避免拖慢通用 PPT 生成。
        // 注：本方法在 map-reduce 长文档分支里会被多次调用，每次都注入；命中时 maxIterations
        // 提高到 5，给 LLM 留调工具 + 整理的回合。
        var skillBlock = BuildSkillBlockForMessage(session);
        var hasSkill = !string.IsNullOrEmpty(skillBlock);
        var phaseTools = hasSkill
            ? _allTools.Where(t => t.Name == "web_fetch").ToList()
            : Array.Empty<ITool>().ToList();
        var maxIter = hasSkill ? 5 : 1;

        var toolConstraint = hasSkill
            ? "如文档缺少用户关心的实时数据（如最新股价），可按上面的主题指引调用 web_fetch 补充；整理完毕后输出最终 Markdown"
            : "直接输出 Markdown 文本，不要调用任何工具";

        var prompt = $"""
            你正在将文档内容整理为 PPT 大纲。

            以下是需要整理的内容：
            {sectionsText}

            请整理为详细的 PPT 大纲，要求：
            - 保留所有关键信息、数据、步骤、命令、配置项等具体内容
            - 每段整理为 200-400 字的详细要点（不要过度压缩！）
            - 每个要点标注建议的 PPT 页面类型：[标题页] / [内容页] / [数据页] / [对比页] / [步骤页] / [总结页]
            - 保留原文中的代码命令、参数配置、版本号等具体信息
            - 删除明显冗余的重复段落，但保留有价值的细节
            - 用 Markdown 格式输出，每个章节用 ## 标题
            {skillBlock}
            重要：不要丢失关键内容！目标是让另一个 AI 仅凭这份大纲就能生成内容充实的 PPT。

            约束：{toolConstraint}。
            """;

        var runtime = CreatePhaseRuntime(phaseTools, [], maxIterations: maxIter);
        runtime.SetRolloutWriter(rolloutWriter);
        try
        {
            return await runtime.RunAsync(
                session, "[PptOrchestrator Phase 2] 提炼内容", ct,
                approvalCallback: (_, _, _) => new ValueTask<bool>(true),
                systemPromptSuffix: prompt);
        }
        finally
        {
            runtime.SetRolloutWriter(null);
        }
    }

    // ── Phase 3: 生成 PPT 脚本（LLM 单次调用） ──────────────

    /// <summary>
    /// 用 SkillSelector 按用户消息匹配 skill，返回要拼到 phasePrompt 的指令块。
    /// PreferFullSkillSet=false 走打分制，只挑命中 triggers/tags 的 skill。
    /// 这样通用主题 PPT（不命中任何 skill）保持原行为，主题专用 skill 才会被注入。
    /// </summary>
    private string BuildSkillBlockForMessage(Session session)
    {
        if (_allSkills.Count == 0) return "";

        // session 里的最近一条用户消息即触发本次 PPT 任务的用户诉求
        var recentUserMessages = session.GetUserMessages().TakeLast(3).Select(t => t.Content).ToList();
        var currentUserMessage = recentUserMessages.LastOrDefault() ?? "";
        var request = TurnContextRequest.FromSession(session, currentUserMessage, preferFullSkillSet: false);
        var selector = new SkillSelector();
        var matched = selector.SelectSkills(request, _allSkills);

        if (matched.Count == 0) return "";

        var sb = new StringBuilder();
        sb.AppendLine();
        sb.AppendLine("主题专用工具指引（来自匹配的 skill，可选按需调用）：");
        foreach (var skill in matched)
        {
            sb.AppendLine($"---");
            sb.AppendLine($"# 技能：{skill.Name}");
            sb.AppendLine(skill.Instructions);
        }
        sb.AppendLine("---");
        return sb.ToString();
    }


    private async Task<string> GeneratePptScriptAsync(
        Session session, string outline, string docTitle,
        RolloutWriter? rolloutWriter, CancellationToken ct)
    {
        var safeName = SanitizeFileName(docTitle);
        var outputPath = $"{TempDir}/{safeName}.pptx";

        var writeFileLine = $"pres.writeFile({{ fileName: \"{outputPath}\" }})";
        var mkdirLine = $"fs.mkdirSync(path.dirname(\"{outputPath}\"), {{ recursive: true }})";

        var prompt = $"""
            基于以下 PPT 大纲，生成完整的 pptxgenjs JavaScript 脚本。

            PPT 标题：{docTitle}
            输出文件路径：{outputPath}

            大纲：
            {outline}

            要求：
            - 使用 pptxgenjs 库，布局 LAYOUT_16x9
            - 选择与主题匹配的颜色方案（不要用默认蓝色）
            - 大纲中每个 ## 章节对应 1-3 页幻灯片（内容多的章节拆成多页）
            - 第一页是标题页，最后一页是总结页
            - 每页幻灯片内容要充实：包含具体的数据、步骤、命令等细节
            - 不要写"详见文档"、"请参考"等空洞内容
            - 使用合适的字体大小：标题 36-44pt，正文 14-16pt
            - 最后一行必须是：{writeFileLine}
            - 确保目录存在：在 writeFile 前加 const fs = require("fs"); const path = require("path"); {mkdirLine};

            约束：
            - 直接输出完整的 JS 代码，不要调用任何工具，不要用 markdown 代码块包裹
            - JS 字符串中如需包含双引号，必须用反引号（`）或转义（\"），不要用裸双引号
            - 确保所有括号、花括号、方括号正确闭合
            - 不要在字符串中嵌套未转义的引号
            """;

        var runtime = CreatePhaseRuntime([], [], maxIterations: 1, overrideMaxHistoryTurns: 1);
        runtime.SetRolloutWriter(rolloutWriter);
        try
        {
            var result = await runtime.RunAsync(
                session, "[PptOrchestrator Phase 3] 生成PPT脚本", ct,
                approvalCallback: (_, _, _) => new ValueTask<bool>(true),
                systemPromptSuffix: prompt);

            // 清理 markdown 代码块包裹
            return CleanJsCode(result);
        }
        finally
        {
            runtime.SetRolloutWriter(null);
        }
    }

    // ── Phase 4: 执行 + 上传（纯代码） ─────────────────────

    private async Task<(string? filePath, string? fileUrl)> ExecuteAndUploadAsync(
        string scriptContent, string safeName, CancellationToken ct)
    {
        // 确保输出目录存在，清理旧文件
        Directory.CreateDirectory(TempDir);
        var pptPath = $"{TempDir}/{safeName}.pptx";
        var fullPptPath = Path.GetFullPath(pptPath);
        if (File.Exists(fullPptPath))
            File.Delete(fullPptPath);

        var scriptPath = $"{TempDir}/create-ppt-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}.js";

        // Step 1: 写脚本文件
        Console.WriteLine($"[PptOrchestrator]   写脚本: {scriptPath}");
        var writeTool = _allTools.FirstOrDefault(t => t.Name == "write_file");
        if (writeTool is not null)
        {
            var writeArgs = JsonSerializer.Serialize(new Dictionary<string, string?>
            {
                ["path"] = scriptPath,
                ["content"] = scriptContent
            });
            var writeResult = await writeTool.ExecuteAsync(writeArgs, ct);
            Console.WriteLine($"[PptOrchestrator]   write_file: {Truncate(writeResult, 100)}");
        }

        // Step 2: 执行脚本
        Console.WriteLine($"[PptOrchestrator]   执行: node {scriptPath}");
        var shellTool = _allTools.FirstOrDefault(t => t.Name == "shell");
        if (shellTool is not null)
        {
            var execArgs = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["command"] = $"node \"{scriptPath}\"",
                ["timeout_seconds"] = 120
            });
            var execResult = await shellTool.ExecuteAsync(execArgs, ct);
            Console.WriteLine($"[PptOrchestrator]   exec: {Truncate(execResult, 200)}");

            // 执行失败 → 直接返回
            if (execResult.Contains("exit: 1") || execResult.Contains("Error:"))
            {
                Console.WriteLine($"[PptOrchestrator]   脚本执行失败，跳过上传");
                return (null, null);
            }
        }

        // Step 3: 检查 pptx 文件
        if (!File.Exists(fullPptPath))
        {
            // 尝试搜索可能的文件名
            var files = Directory.GetFiles(TempDir, "*.pptx");
            if (files.Length > 0)
            {
                fullPptPath = files[^1]; // 取最新的
                Console.WriteLine($"[PptOrchestrator]   找到 PPT 文件: {fullPptPath}");
            }
            else
            {
                Console.WriteLine("[PptOrchestrator]   PPT 文件未生成");
                return (null, null);
            }
        }

        // Step 4: 上传到飞书
        Console.WriteLine($"[PptOrchestrator]   上传: {fullPptPath}");
        var feishuTool = _allTools.FirstOrDefault(t => t.Name == "feishu_cli");
        if (feishuTool is not null)
        {
            try
            {
                var uploadArgs = JsonSerializer.Serialize(new Dictionary<string, string?>
                {
                    ["action"] = "upload_file",
                    ["file_path"] = fullPptPath
                });
                var uploadResult = await feishuTool.ExecuteAsync(uploadArgs, ct);
                Console.WriteLine($"[PptOrchestrator]   upload: {Truncate(uploadResult, 200)}");

                var fileUrl = ExtractJsonValue(uploadResult, "url")
                    ?? ExtractJsonValue(uploadResult, "file_url")
                    ?? ExtractJsonValue(uploadResult, "link");

                return (fullPptPath, fileUrl);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[PptOrchestrator]   上传失败: {ex.Message}");
                return (fullPptPath, null);
            }
        }

        return (fullPptPath, null);
    }

    // ── 辅助方法 ────────────────────────────────────────────

    private AgentRuntime CreatePhaseRuntime(
        IReadOnlyList<ITool> tools, IReadOnlyList<IToolHook> hooks, int maxIterations,
        int? overrideMaxHistoryTurns = null)
    {
        return new AgentRuntime(
            _chatClient, tools, _baseSystemPrompt, hooks,
            maxHistoryTurns: overrideMaxHistoryTurns ?? _maxHistoryTurns,
            maxIterations: maxIterations,
            compactionPolicy: _compactionPolicy);
    }

    private static string? ExtractDocumentId(string message)
    {
        // 从 URL 中提取: https://xxx.feishu.cn/docx/DOC_ID 或 https://xxx.feishu.cn/docx/DOC_ID?...
        var match = Regex.Match(message, @"feishu\.cn/docx/([A-Za-z0-9]+)", RegexOptions.IgnoreCase);
        if (match.Success)
            return match.Groups[1].Value;

        // 从 URL 中提取: https://xxx.feishu.cn/wiki/DOC_ID
        match = Regex.Match(message, @"feishu\.cn/wiki/([A-Za-z0-9]+)", RegexOptions.IgnoreCase);
        if (match.Success)
            return match.Groups[1].Value;

        return null;
    }

    private static string ExtractDirectContentTitle(string message)
    {
        // 尝试从用户消息中抽主题描述：[「」『』《》【】] 包裹的内容
        var match = Regex.Match(message, @"[「『《【](.+?)[」』》】]");
        if (match.Success)
            return Truncate(match.Groups[1].Value.Trim(), 50);

        // 兜底：消息前 20 字
        var fallback = message.Trim();
        return string.IsNullOrEmpty(fallback) ? "对话内容整理" : Truncate(fallback, 20);
    }

    private static string? ExtractDocumentName(string message)
    {
        // 提取"参考 XXX 文档"中的文档名称
        var match = Regex.Match(message, @"参考\s*[「「『【《]?\s*(.+?)\s*[」』】》]?\s*(?:文档|来写|整理|制作)", RegexOptions.IgnoreCase);
        if (match.Success)
            return match.Groups[1].Value.Trim();

        // 提取括号中的文档名称
        match = Regex.Match(message, @"[「『【《](.+?)[」』】》]", RegexOptions.IgnoreCase);
        if (match.Success)
            return match.Groups[1].Value.Trim();

        // 提取"参考 xxx"中的名称
        match = Regex.Match(message, @"参考\s+(.+?)(?:\s+(?:来|进行|整理|写|制作|生成))", RegexOptions.IgnoreCase);
        if (match.Success)
            return match.Groups[1].Value.Trim();

        return null;
    }

    private async Task<string?> SearchDocumentByNameAsync(string docName, CancellationToken ct)
    {
        var feishuTool = _allTools.FirstOrDefault(t => t.Name == "feishu_cli");
        if (feishuTool is null) return null;

        try
        {
            var searchArgs = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["action"] = "search_docs",
                ["query"] = docName,
                ["max_results"] = 3,
                ["format"] = "json"
            });

            var searchResult = await feishuTool.ExecuteAsync(searchArgs, ct);
            Console.WriteLine($"[PptOrchestrator]   search_docs 结果: {Truncate(searchResult, 300)}");

            // 从搜索结果中提取第一个文档 ID
            return ExtractJsonValue(searchResult, "document_id")
                ?? ExtractJsonValue(searchResult, "doc_id")
                ?? ExtractJsonValue(searchResult, "id");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[PptOrchestrator]   search_docs 失败: {ex.Message}");
            return null;
        }
    }

    private static string ExtractDocContent(string readResult)
    {
        // read_doc 返回 JSON 格式，提取 content 字段
        if (readResult.Contains("\"ok\": true") || readResult.Contains("\"ok\":true"))
        {
            // 从 JSON 中提取 content
            var contentKey = "\"content\":";
            var idx = readResult.IndexOf(contentKey, StringComparison.Ordinal);
            if (idx < 0)
            {
                // 可能是 pretty 格式，直接返回
                if (readResult.Contains("<title>"))
                    return readResult;

                return readResult;
            }

            var start = readResult.IndexOf('"', idx + contentKey.Length);
            if (start < 0) return readResult;

            // 找到 content 字符串的结束引号（处理转义）
            var end = start + 1;
            while (end < readResult.Length)
            {
                if (readResult[end] == '\\' && end + 1 < readResult.Length)
                {
                    end += 2;
                    continue;
                }
                if (readResult[end] == '"')
                    break;
                end++;
            }

            if (end >= readResult.Length) return readResult;

            var content = readResult.AsSpan((start + 1)..end).ToString();
            // 反转义 JSON 字符串
            return content.Replace("\\n", "\n").Replace("\\t", "\t").Replace("\\\"", "\"");
        }

        // pretty 格式直接返回
        return readResult;
    }

    private static List<DocumentSection> SplitByHeadings(string content)
    {
        var sections = new List<DocumentSection>();

        // 按 h1/h2 标题切分
        var pattern = @"(<h[12][^>]*>|^##\s)";
        var splits = Regex.Split(content, pattern, RegexOptions.Multiline);

        var currentTitle = "概述";
        var currentContent = new StringBuilder();

        foreach (var part in splits)
        {
            if (string.IsNullOrWhiteSpace(part)) continue;

            if (Regex.IsMatch(part, @"^<h[12]") || part.StartsWith("## "))
            {
                // 保存当前 section
                if (currentContent.Length > 0)
                {
                    var trimmed = currentContent.ToString().Trim();
                    if (!string.IsNullOrWhiteSpace(trimmed))
                    {
                        sections.Add(new DocumentSection
                        {
                            Title = CleanTitle(currentTitle),
                            Content = Truncate(trimmed, SectionMaxLength)
                        });
                    }
                }

                // 开始新 section
                currentTitle = Regex.Replace(part, @"<[^>]+>|#+\s*", "").Trim();
                currentContent.Clear();
            }
            else
            {
                currentContent.AppendLine(part);
            }
        }

        // 最后一个 section
        if (currentContent.Length > 0)
        {
            var trimmed = currentContent.ToString().Trim();
            if (!string.IsNullOrWhiteSpace(trimmed))
            {
                sections.Add(new DocumentSection
                {
                    Title = CleanTitle(currentTitle),
                    Content = Truncate(trimmed, SectionMaxLength)
                });
            }
        }

        // 如果没有分段成功，整篇作为一个 section
        if (sections.Count == 0)
        {
            sections.Add(new DocumentSection
            {
                Title = "全文",
                Content = Truncate(content, SectionMaxLength)
            });
        }

        return sections;
    }

    private static List<List<DocumentSection>> SplitIntoBatches(List<DocumentSection> sections, int maxBatchLength)
    {
        var batches = new List<List<DocumentSection>>();
        var current = new List<DocumentSection>();
        var currentLength = 0;

        foreach (var section in sections)
        {
            if (currentLength + section.Content.Length > maxBatchLength && current.Count > 0)
            {
                batches.Add(current);
                current = [];
                currentLength = 0;
            }

            current.Add(section);
            currentLength += section.Content.Length;
        }

        if (current.Count > 0)
            batches.Add(current);

        return batches;
    }

    private static string CleanTitle(string raw)
    {
        var cleaned = Regex.Replace(raw, @"<[^>]+>|#+\s*", "").Trim();
        // 去除 emoji 和特殊字符，保留中文和字母数字
        return string.IsNullOrWhiteSpace(cleaned) ? "未命名" : Truncate(cleaned, 50);
    }

    private static string CleanJsCode(string raw)
    {
        // 去掉 markdown 代码块包裹 ```javascript ... ``` 或 ``` ... ```
        var match = Regex.Match(raw, @"```(?:javascript|js)?\s*\n([\s\S]*?)\n```");
        if (match.Success)
            return match.Groups[1].Value.Trim();

        return raw.Trim();
    }

    private static string? ExtractJsonValue(string json, string key)
    {
        var pattern = $"\"{key}\"";
        var idx = json.IndexOf(pattern, StringComparison.Ordinal);
        if (idx < 0) return null;
        var colon = json.IndexOf(':', idx + pattern.Length);
        if (colon < 0) return null;
        var start = json.IndexOf('"', colon + 1);
        if (start < 0) return null;
        var end = json.IndexOf('"', start + 1);
        if (end < 0) return null;
        return json[(start + 1)..end];
    }

    private static string SanitizeFileName(string title)
    {
        var safe = Regex.Replace(title, @"[<>:""/\\|?*\x00-\x1F]", "");
        safe = Regex.Replace(safe, @"\s+", "-");
        return Truncate(safe.Trim('-'), 60);
    }

    private static string Truncate(string value, int maxLength)
        => value.Length <= maxLength ? value : value[..maxLength] + "...";

    // ── 最后一棒：自然语言总结 ──────────────────────────
    // 设计原则见 FeishuWebhook：不管 PPT / Report / 自由 LLM 哪条路径，
    // 任务最后一棒都必须是 LLM 写的人话总结，不能是执行回执。
    // 带 30s 超时降级，避免 GLM-5.1 长 context 下 hang 导致最终无回复。

    private async Task<string> BuildNaturalLanguageSummaryAsync(
        string userMessage, string title, string script,
        string? fileUrl, string fallbackReceipt, CancellationToken ct)
    {
        const int summaryTimeoutSeconds = 30;
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(summaryTimeoutSeconds));

        try
        {
            var scriptDigest = Truncate(script, 2000);
            var urlLine = string.IsNullOrEmpty(fileUrl) ? "" : $"\n\n📎 PPT 链接：{fileUrl}";

            var prompt = $"""
你刚刚为用户生成了一份 PPT。请基于以下信息，给用户写一段 150-300 字的自然语言总结。

用户原始诉求：
{Truncate(userMessage, 500)}

PPT 标题：{title}

PPT 脚本内容（前 2000 字）：
{scriptDigest}

要求：
- 第一人称"我"，告诉用户你做了什么、PPT 涵盖了哪些要点
- 自然口语化，不要堆砌 emoji
- 不要写"已生成""已上传"这种执行回执式的播报
- 结尾用一行附上 PPT 链接
""";

            var messages = new List<ChatMessage>
            {
                new(ChatRole.System, "你是一名简洁专业的助手，正在向用户汇报刚完成的工作成果。"),
                new(ChatRole.User, prompt)
            };

            var response = await _chatClient.GetResponseAsync(messages, options: null, timeoutCts.Token);
            var text = response.Text?.Trim();
            return string.IsNullOrWhiteSpace(text)
                ? fallbackReceipt
                : text + urlLine;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            Console.WriteLine($"[PptOrchestrator] 自然语言总结超时 (>{summaryTimeoutSeconds}s)，降级到执行回执");
            return fallbackReceipt;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[PptOrchestrator] 自然语言总结失败，降级到执行回执: {ex.Message}");
            return fallbackReceipt;
        }
    }
}
