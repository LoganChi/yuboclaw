using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;

namespace Yubo.AI.Claw;

/// <summary>
/// 报告生成确定性管线。将报告流程拆为4个 Phase，每个 Phase 由独立的 AgentRuntime 执行。
/// 代码控制 Phase 转换和工具可用性，LLM 负责创意工作（搜索词、报告内容、图片 prompt）。
/// </summary>
public sealed class ReportOrchestrator
{
    private readonly IChatClient _chatClient;
    private readonly IReadOnlyList<ITool> _allTools;
    private readonly IReadOnlyList<SkillDefinition> _allSkills;
    private readonly string? _baseSystemPrompt;
    private readonly CompactionPolicy? _compactionPolicy;
    private readonly int? _maxHistoryTurns;

    public ReportOrchestrator(
        IChatClient chatClient,
        IReadOnlyList<ITool> allTools,
        IReadOnlyList<SkillDefinition> allSkills,
        string? baseSystemPrompt = null,
        CompactionPolicy? compactionPolicy = null,
        int? maxHistoryTurns = null)
    {
        _chatClient = chatClient;
        _allTools = allTools;
        _allSkills = allSkills;
        _baseSystemPrompt = baseSystemPrompt;
        _compactionPolicy = compactionPolicy;
        _maxHistoryTurns = maxHistoryTurns;
    }

    public async Task<ReportResult> RunAsync(
        Session session,
        string userMessage,
        RolloutWriter? rolloutWriter,
        IReadOnlyList<IToolHook> externalHooks,
        CancellationToken ct)
    {
        var state = new ReportPhaseState();
        var collectorHook = new ReportStateCollectorHook();
        var phaseHooks = externalHooks.Append(collectorHook).ToList();
        var completedPhase = ReportPhase.None;

        try
        {
            // ── Phase 0: 财经行情预取（确定性，LLM 不参与）─────
            // 把"接口调用+字段解析"这件确定性活从 LLM 手里拿走：代码直接调
            // finance-report skill 的 fetch_quote.py，拿结构化行情 JSON 注入 Phase 1。
            // 模式参照 PptOrchestrator 的 shell 调用；LLM 不碰 shell，安全。
            // 仅当财经主题 + shell 可用 + skill 已安装时执行；任何失败静默降级到原 web_fetch 流程。
            if (IsFinanceTopic(userMessage))
            {
                state.PrefetchedMarketData = await PrefetchMarketDataAsync(ct);
                if (!string.IsNullOrEmpty(state.PrefetchedMarketData))
                    Console.WriteLine($"[ReportOrchestrator] === Phase 0: 行情预取成功 ({state.PrefetchedMarketData.Length} chars) ===");
            }

            // ── Phase 1: 搜索 + 提炼 ──────────────────────────
            Console.WriteLine("[ReportOrchestrator] === Phase 1/4: Search + Distill ===");
            var searchResult = await RunSearchDistillPhase(session, userMessage, state, phaseHooks, rolloutWriter, ct);
            // 代码层兜底：剥离笔记里的飞书文档 URL。
            // 根因：web_search 全失败时 LLM 会从 memory_search 读到旧会话摘要，
            // 摘要里残留着历史 doc URL（往往是空文档），不让 Phase 2 LLM 看到它们。
            state.SearchNotes = StripFeishuUrls(searchResult);
            foreach (var link in collectorHook.CollectedSourceLinks)
                state.SourceLinks.Add(link);
            completedPhase = ReportPhase.SearchDistill;

            // ── Phase 2: 创建文档 + 封面图 ─────────────────────
            Console.WriteLine("[ReportOrchestrator] === Phase 2/4: Create Doc + Cover ===");
            await RunCreateDocPhase(session, state, phaseHooks, rolloutWriter, ct);
            state.DocumentId ??= collectorHook.LastDocumentId;
            state.DocumentTitle ??= collectorHook.LastDocumentTitle;
            state.CoverImagePath ??= collectorHook.LastImagePath;
            completedPhase = ReportPhase.CreateDoc;

            if (string.IsNullOrEmpty(state.DocumentId))
            {
                return ReportResult.Failed("文档创建失败，未获得 document_id。", completedPhase);
            }

            state.DocumentUrl = $"https://bytedance.feishu.cn/docx/{state.DocumentId}";

            // ── Phase 3: 插入配图 ──────────────────────────────
            Console.WriteLine("[ReportOrchestrator] === Phase 3/4: Insert Images ===");
            collectorHook.ResetImages();
            try
            {
                await RunInsertImagesPhase(session, state, phaseHooks, rolloutWriter, ct);
                state.ImagesInserted = collectorHook.CollectedImagePaths.Count;
            }
            catch (Exception ex)
            {
                // 图片插入失败不应阻塞整个流程
                Console.WriteLine($"[ReportOrchestrator] Phase 3 失败（继续 Phase 4）: {ex.Message}");
            }
            completedPhase = ReportPhase.InsertImages;

            // ── Phase 4: 自然语言总结（LLM 写，带超时降级） ─────
            // 设计原则见 FeishuWebhook：不管 PPT / Report / 自由 LLM 哪条路径，
            // 任务最后一棒都必须是 LLM 写的人话总结，不能是执行回执。
            Console.WriteLine("[ReportOrchestrator] === Phase 4/4: Natural Language Summary ===");
            var receipt = BuildSummary(state); // 执行回执，作为 LLM 总结的降级 fallback
            var summary = await BuildNaturalLanguageSummaryAsync(
                userMessage, state.DocumentTitle ?? "报告", state.ReportContent,
                state.DocumentUrl, receipt, ct);
            completedPhase = ReportPhase.Summarize;

            return new ReportResult
            {
                Success = true,
                Summary = summary,
                DocumentId = state.DocumentId,
                DocumentTitle = state.DocumentTitle,
                DocumentUrl = state.DocumentUrl,
                CompletedPhase = completedPhase
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Console.WriteLine($"[ReportOrchestrator] 管线异常: {ex}");

            // 文档已创建 → 返回文档链接作为降级结果
            if (!string.IsNullOrEmpty(state.DocumentId))
            {
                return new ReportResult
                {
                    Success = true,
                    Summary = $"📄 {state.DocumentTitle ?? "报告"}\n" +
                              $"🔗 https://bytedance.feishu.cn/docx/{state.DocumentId}\n" +
                              $"📌 报告已生成，配图可能不完整。",
                    DocumentId = state.DocumentId,
                    DocumentTitle = state.DocumentTitle,
                    DocumentUrl = $"https://bytedance.feishu.cn/docx/{state.DocumentId}",
                    CompletedPhase = completedPhase
                };
            }

            return ReportResult.Failed(ex.Message, completedPhase);
        }
    }

    // ── Phase 1: 搜索 + 提炼 ──────────────────────────────────

    private async Task<string> RunSearchDistillPhase(
        Session session, string userMessage, ReportPhaseState state,
        IReadOnlyList<IToolHook> hooks, RolloutWriter? rolloutWriter, CancellationToken ct)
    {
        var phaseTools = _allTools
            .Where(t => t.Name is "web_search" or "web_fetch" or "memory" or "memory_search")
            .ToList();

        // 报告管线绕过 TurnContextAssembler，skill 系统不会自动注入。
        // 这里用 SkillSelector 按用户消息匹配相关 skill，把正文拼进 phasePrompt：
        //   - 股票/行情主题 → 注入 stock-data 的腾讯/新浪接口指令，LLM 才会调 web_fetch 拿实时数据
        //   - 宏观/热点主题 → 注入 macro-sentinel 的 NewsNow 接口指令
        //   - 通用主题（不命中任何 skill）→ skillBlock 为空，行为跟之前一致
        // 关键：phaseTools 已包含 web_fetch，加上 skill 指令后 LLM 才知道"用 web_fetch 调哪个 URL"。
        var skillBlock = SkillBlockBuilder.BuildSkillBlock(
            session, userMessage, _allSkills,
            "主题专用工具指引（来自匹配的 skill，与上面的通用 web_search 配合使用）：");

        // Phase 0 预取的行情数据（仅财经主题有值）：注入 phasePrompt，让 LLM 直接用、不再调腾讯接口。
        var marketDataBlock = string.IsNullOrEmpty(state.PrefetchedMarketData)
            ? ""
            : $"""

            ## 已预取的实时行情（fetch_quote.py 脚本获取，直接用于笔记，不要再调腾讯行情接口）
            {state.PrefetchedMarketData}
            请在笔记「市场总览」「数据看板」维度直接引用以上数据并标注时点，行情部分无需再 web_fetch。
            """;

        var phasePrompt = $"""
            你处于报告生成流程的第1阶段：搜索与提炼。

            任务：
            1. 根据用户需求，并行发起5-7个 web_search 查询，覆盖各个维度（热点新闻、财经要闻、科技动态、国际局势、政策监管、市场数据等）
            2. 对搜索中发现的重要线索，可选择性使用 web_fetch 深入阅读（最多3个页面），获取关键细节、数据、引用
            3. 将所有搜索结果整理为详细笔记（2000-4000字），包含：
               - 每个主题的关键事实、具体数据、时间、来源
               - 不同来源的交叉验证
               - 重要引用原文（简短）
               - 趋势分析和关联点
            4. 调用 memory 保存笔记，key 为 "report-notes-[今天日期]"
            5. 最后返回完整笔记内容作为纯文本
            {skillBlock}{marketDataBlock}
            约束：
            - 笔记要详实：保留足够细节供下一阶段撰写报告，不要过度压缩
            - 每个主题5-10条要点，保留关键数据和具体信息
            - 删除明显重复的内容，但保留不同角度的信息
            - 完成后返回笔记文本，不要做其他操作
            """;

        var runtime = CreatePhaseRuntime(phaseTools, hooks, maxIterations: 10);
        runtime.SetRolloutWriter(rolloutWriter);
        try
        {
            var result = await runtime.RunAsync(
                session, $"[Phase 1/4] {userMessage}", ct,
                approvalCallback: (_, _, _) => new ValueTask<bool>(true),
                systemPromptSuffix: phasePrompt);

            if (string.IsNullOrWhiteSpace(result) || result.StartsWith("["))
            {
                Console.WriteLine("[ReportOrchestrator] Phase 1 搜索结果为空，用用户原始消息继续");
                return userMessage;
            }

            return result;
        }
        finally
        {
            runtime.SetRolloutWriter(null);
        }
    }

    // ── Phase 2: 创建文档 + 封面图（分步执行） ──────────────────

    private async Task RunCreateDocPhase(
        Session session, ReportPhaseState state,
        IReadOnlyList<IToolHook> hooks, RolloutWriter? rolloutWriter, CancellationToken ct)
    {
        var notesPreview = state.SearchNotes ?? "(无搜索笔记)";
        var hasSources = state.SourceLinks.Count > 0;
        var sourcesBlock = BuildSourcesBlock(state.SourceLinks);

        // ── Step 1: LLM 撰写报告正文（纯文本输出，不调工具）──
        Console.WriteLine($"[ReportOrchestrator]   Step 1/3: LLM 撰写报告正文 (sources={state.SourceLinks.Count})");

        // 用户诉求：参考来源链接是必要的（外部原始报道），但绝不能出现飞书文档 URL。
        // 之前的 bug：web_search 全失败时，LLM 从 memory_search 读到旧会话摘要里的飞书 doc URL
        // （很可能是历史上自由循环 create_doc 不带 content 留下的空文档），把它当参考源塞进新报告。
        string sourcesDirective;
        if (hasSources)
        {
            sourcesDirective = $"""
                - 末尾附上「## 参考来源」章节，**仅使用以下外部来源**：
                {sourcesBlock}
                - 不要在参考来源里添加上述列表之外的任何 URL
                """;
        }
        else
        {
            sourcesDirective = """
                - 本轮外部搜索全部失败，没有可引用的外部来源
                - 不要写「## 参考来源」章节
                - 报告开头用一段明确说明「本报告基于历史笔记生成，未接入实时搜索，请谨慎参考」
                """;
        }

        var contentPrompt = $"""
            你处于报告生成流程的第2阶段：撰写报告正文。

            搜索笔记：
            {notesPreview}

            任务：
            - 基于搜索笔记，撰写完整的分析报告（纯 Markdown 格式）
            - 报告结构：## 摘要 → ## 分章节正文（3-6个章节，每章节有充分的论述和数据）→ ## 总结
            {sourcesDirective}

            约束：
            - 直接输出 Markdown 文本，不要调用任何工具
            - 标题用 ## 和 ### 分级
            - 总字数 4000-8000 字，每个章节要有深度分析，不要只列要点
            - 第一行的 ## 标题即为报告标题
            - **正文（## 摘要、## 分章节正文、## 总结这些章节）里禁止出现任何 URL**
              不管是外部链接、飞书链接还是其他链接，正文必须是纯文本叙述
              如果一定要引用数据出处，用文字描述（如"据新华社报道"），不要写 URL
            - **只有「## 参考来源」章节允许出现 URL**，且只允许外部网页（新闻、报道、文章、官方公告）
            - **绝对禁止**在报告任何位置出现飞书文档链接
              （feishu.cn、bytedance.feishu.cn、larksuite.com 域名，或路径含 /docx/、/wiki/、/sheets/、/base/）
            - 搜索笔记里如果出现飞书文档 URL，那是历史会话残留，**必须忽略**
            """;

        var contentRuntime = CreatePhaseRuntime([], [], maxIterations: 1);
        contentRuntime.SetRolloutWriter(rolloutWriter);
        string reportContent;
        try
        {
            reportContent = await contentRuntime.RunAsync(
                session, "[Phase 2a] 撰写报告正文", ct,
                approvalCallback: (_, _, _) => new ValueTask<bool>(true),
                systemPromptSuffix: contentPrompt);
        }
        finally
        {
            contentRuntime.SetRolloutWriter(null);
        }

        if (string.IsNullOrWhiteSpace(reportContent))
        {
            Console.WriteLine("[ReportOrchestrator] Phase 2a 报告内容为空");
            return;
        }

        // ── Step 2: 代码直接调用 feishu_cli create_doc（不经过 LLM）──
        Console.WriteLine("[ReportOrchestrator]   Step 2/3: 创建飞书文档");

        var docTitle = ExtractFirstHeading(reportContent) ?? "分析报告";
        var feishuTool = _allTools.FirstOrDefault(t => t.Name == "feishu_cli");

        if (feishuTool is not null)
        {
            var createArgs = JsonSerializer.Serialize(new Dictionary<string, string?>
            {
                ["action"] = "create_doc",
                ["title"] = docTitle,
                ["content"] = reportContent
            });
            var createResult = await feishuTool.ExecuteAsync(createArgs, ct);
            var docId = ExtractJsonValue(createResult, "document_id");

            if (!string.IsNullOrEmpty(docId))
            {
                state.DocumentId = docId;
                state.DocumentTitle = docTitle;
                state.ReportContent = reportContent;
                Console.WriteLine($"[ReportOrchestrator]   文档创建成功: {docTitle} ({docId})");
            }
            else
            {
                Console.WriteLine($"[ReportOrchestrator]   文档创建失败: {Truncate(createResult, 200)}");
            }
        }

        // ── Step 3: LLM 生成封面配图（只暴露 image_gen）──
        Console.WriteLine("[ReportOrchestrator]   Step 3/3: 生成封面配图");

        var imageTools = _allTools.Where(t => t.Name == "image_gen").ToList();
        if (imageTools.Count > 0)
        {
            var imagePrompt = $"""
                报告标题：{docTitle}

                请调用 image_gen 生成一张与报告主题相关的封面配图。
                - size 用 "1920x1080"
                - prompt 要具体描述画面内容，体现报告核心主题
                """;

            var imageRuntime = CreatePhaseRuntime(imageTools, hooks, maxIterations: 2, overrideMaxHistoryTurns: 1);
            imageRuntime.SetRolloutWriter(rolloutWriter);
            try
            {
                await imageRuntime.RunAsync(
                    session, "[Phase 2c] 生成封面配图", ct,
                    approvalCallback: (_, _, _) => new ValueTask<bool>(true),
                    systemPromptSuffix: imagePrompt);
            }
            finally
            {
                imageRuntime.SetRolloutWriter(null);
            }
        }
    }

    // ── Phase 3: 插入配图（确定性代码编排） ───────────────────

    private async Task RunInsertImagesPhase(
        Session session, ReportPhaseState state,
        IReadOnlyList<IToolHook> hooks, RolloutWriter? rolloutWriter, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(state.DocumentId))
        {
            Console.WriteLine("[ReportOrchestrator] 跳过 Phase 3: 文档未创建");
            return;
        }

        var feishuTool = _allTools.FirstOrDefault(t => t.Name == "feishu_cli");
        var imageGenTool = _allTools.FirstOrDefault(t => t.Name == "image_gen");

        if (feishuTool is null)
        {
            Console.WriteLine("[ReportOrchestrator] 跳过 Phase 3: feishu_cli 不可用");
            return;
        }

        // Step 1: 读取文档结构，提取章节标题
        Console.WriteLine("[ReportOrchestrator]   Step 1: 读取文档结构");
        var readArgs = JsonSerializer.Serialize(new Dictionary<string, string?>
        {
            ["action"] = "read_doc",
            ["document_id"] = state.DocumentId,
            ["format"] = "pretty"
        });
        var readResult = await feishuTool.ExecuteAsync(readArgs, ct);
        var headings = ExtractHeadings(readResult);
        Console.WriteLine($"[ReportOrchestrator]   找到 {headings.Count} 个章节标题");

        // Step 2: 插入封面图（如果有）
        if (!string.IsNullOrEmpty(state.CoverImagePath))
        {
            Console.WriteLine("[ReportOrchestrator]   Step 2: 插入封面图");
            try
            {
                var insertArgs = JsonSerializer.Serialize(new Dictionary<string, string?>
                {
                    ["action"] = "insert_media",
                    ["document_id"] = state.DocumentId,
                    ["file_path"] = state.CoverImagePath,
                    ["image_width"] = "560",
                    ["align"] = "center"
                });
                await feishuTool.ExecuteAsync(insertArgs, ct);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ReportOrchestrator]   封面图插入失败: {ex.Message}");
            }
        }

        // Step 3: 生成配图 prompt（LLM 单次调用）
        if (imageGenTool is null || headings.Count == 0)
        {
            Console.WriteLine("[ReportOrchestrator]   跳过配图: image_gen 不可用或无章节标题");
            return;
        }

        Console.WriteLine("[ReportOrchestrator]   Step 3: LLM 生成配图 prompt");
        var headingsList = string.Join("\n", headings.Select((h, i) => $"  {i + 1}. {h}"));
        var promptGenPrompt = $"""
            你在为报告生成配图 prompt。

            报告标题：{state.DocumentTitle}
            文档章节：
            {headingsList}

            请为其中 2-3 个核心章节生成配图描述，每个描述一行，格式（必须用阿拉伯数字）：
            数字序号|图片prompt描述

            示例：
            3|一幅等距视角的3D科技流水线插图...

            要求：
            - 序号必须是阿拉伯数字（1, 2, 3...），不要用中文数字
            - prompt 描述要具体、可视化，适合 AI 生图
            - 风格统一：专业商务风格，科技感
            - 不要选摘要和总结章节
            - 直接输出，不要调用任何工具
            """;

        var promptRuntime = CreatePhaseRuntime([], [], maxIterations: 1, overrideMaxHistoryTurns: 1);
        promptRuntime.SetRolloutWriter(rolloutWriter);
        string promptsText;
        try
        {
            promptsText = await promptRuntime.RunAsync(
                session, "[Phase 3] 生成配图 prompt", ct,
                approvalCallback: (_, _, _) => new ValueTask<bool>(true),
                systemPromptSuffix: promptGenPrompt);
        }
        finally
        {
            promptRuntime.SetRolloutWriter(null);
        }

        // Step 4: 逐张生成图片并插入
        Console.WriteLine($"[ReportOrchestrator]   LLM prompt 输出: {Truncate(promptsText, 300)}");
        var imagePrompts = ParseImagePrompts(promptsText, headings);
        Console.WriteLine($"[ReportOrchestrator]   Step 4: 生成并插入 {imagePrompts.Count} 张配图");

        foreach (var (headingIdx, imagePrompt) in imagePrompts)
        {
            try
            {
                // 调 LLM 生成图片
                var genPrompt = $"请调用 image_gen 生成图片：{imagePrompt}，size 用 1024x1024";
                var genRuntime = CreatePhaseRuntime(
                    [imageGenTool], hooks, maxIterations: 2, overrideMaxHistoryTurns: 1);
                genRuntime.SetRolloutWriter(rolloutWriter);
                string genResult;
                try
                {
                    genResult = await genRuntime.RunAsync(
                        session, $"[Phase 3] 生成配图: {headingIdx}", ct,
                        approvalCallback: (_, _, _) => new ValueTask<bool>(true),
                        systemPromptSuffix: genPrompt);
                }
                finally
                {
                    genRuntime.SetRolloutWriter(null);
                }

                // 从 LLM 结果中提取图片路径
                var imagePath = ExtractImagePath(genResult);
                if (string.IsNullOrEmpty(imagePath))
                {
                    Console.WriteLine($"[ReportOrchestrator]   配图路径未找到，跳过");
                    continue;
                }

                // 插入到对应章节后面
                var selection = headings.Count > headingIdx ? headings[headingIdx] : null;
                Console.WriteLine($"[ReportOrchestrator]   插入配图到: {selection}");

                var insertArgs = JsonSerializer.Serialize(new Dictionary<string, string?>
                {
                    ["action"] = "insert_media",
                    ["document_id"] = state.DocumentId,
                    ["file_path"] = imagePath,
                    ["image_width"] = "560",
                    ["selection"] = selection,
                    ["align"] = "center"
                });
                var insertResult = await feishuTool.ExecuteAsync(insertArgs, ct);
                Console.WriteLine($"[ReportOrchestrator]   insert_media: {Truncate(insertResult, 100)}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ReportOrchestrator]   配图 {headingIdx} 失败: {ex.Message}");
            }
        }
    }

    /// <summary>从文档内容中提取 h2/h3 标题（兼容单行 HTML 和多行 Markdown）</summary>
    private static List<string> ExtractHeadings(string docContent)
    {
        var headings = new List<string>();

        // HTML 格式：<h2>标题</h2>（可能在同一行）
        var hMatches = System.Text.RegularExpressions.Regex.Matches(
            docContent, @"<h[23][^>]*>([^<]+)</h[23]>");
        foreach (System.Text.RegularExpressions.Match m in hMatches)
        {
            var text = m.Groups[1].Value.Trim();
            if (!string.IsNullOrWhiteSpace(text) && text.Length > 1)
                headings.Add(text);
        }

        // Markdown 格式：## 标题
        if (headings.Count == 0)
        {
            foreach (var line in docContent.Split('\n'))
            {
                var trimmed = line.Trim();
                if (trimmed.StartsWith("## ") || trimmed.StartsWith("### "))
                {
                    var text = trimmed.TrimStart('#', ' ').Trim();
                    if (!string.IsNullOrWhiteSpace(text))
                        headings.Add(text);
                }
            }
        }

        return headings;
    }

    /// <summary>解析 LLM 输出的配图描述（兼容多种格式）</summary>
    private static List<(int headingIdx, string prompt)> ParseImagePrompts(string text, List<string> headings)
    {
        var result = new List<(int, string)>();

        foreach (var line in text.Split('\n'))
        {
            var trimmed = line.Trim();
            if (string.IsNullOrWhiteSpace(trimmed)) continue;

            // 格式1: "序号|prompt"
            var pipeIdx = trimmed.IndexOf('|');
            if (pipeIdx > 0)
            {
                var numPart = trimmed[..pipeIdx].Trim();
                if (int.TryParse(numPart, out var idx) && idx >= 1 && idx <= headings.Count)
                {
                    var prompt = trimmed[(pipeIdx + 1)..].Trim();
                    if (!string.IsNullOrWhiteSpace(prompt))
                        result.Add((idx - 1, prompt));
                    continue;
                }
            }

            // 格式2: "序号. prompt" 或 "序号、prompt"
            var dotMatch = System.Text.RegularExpressions.Regex.Match(
                trimmed, @"^(\d+)\s*[.、．]\s*(.+)$");
            if (dotMatch.Success && int.TryParse(dotMatch.Groups[1].Value, out var idx2)
                && idx2 >= 1 && idx2 <= headings.Count)
            {
                var prompt = dotMatch.Groups[2].Value.Trim();
                if (!string.IsNullOrWhiteSpace(prompt))
                    result.Add((idx2 - 1, prompt));
                continue;
            }

            // 格式3: "章节标题：prompt" — 匹配已有标题
            foreach (var heading in headings.Select((h, i) => (h, i)))
            {
                if (trimmed.StartsWith(heading.h) && trimmed.Length > heading.h.Length + 1)
                {
                    var sep = trimmed[heading.h.Length];
                    if (sep is '：' or ':' or '|' or '—' or '-')
                    {
                        var prompt = trimmed[(heading.h.Length + 1)..].Trim();
                        if (!string.IsNullOrWhiteSpace(prompt))
                            result.Add((heading.i, prompt));
                        break;
                    }
                }
            }
        }

        return result.Take(3).ToList();
    }

    /// <summary>从 LLM / image_gen 输出中提取本地图片文件路径</summary>
    private static string? ExtractImagePath(string llmOutput)
    {
        // image_gen 工具返回格式："Image URL: https://...\nSaved to: C:\...\img-xxx.png"
        // 优先提取 "Saved to:" 行，避免被 URL 里的 s:// 误匹配
        var savedToMatch = System.Text.RegularExpressions.Regex.Match(
            llmOutput, @"Saved to:\s*([A-Za-z]:[\\\/][^\s"")\]]+\.(?:png|jpg|jpeg|webp))",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (savedToMatch.Success)
            return savedToMatch.Groups[1].Value;

        // 兜底：匹配 Windows 本地路径，排除 http(s):// 开头的 URL
        // 用负回顾断言排除 URL：路径前不能是 http:/ 或 https:/
        var winMatch = System.Text.RegularExpressions.Regex.Match(
            llmOutput, @"(?<![\/])([A-Za-z]):[\\\/][^\s"")\]]+\.(?:png|jpg|jpeg|webp)",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        // 过滤掉 URL 残片（如 https:// 里的 s:/）
        if (winMatch.Success)
        {
            var path = winMatch.Value;
            // 检查前一个字符不是 URL 的一部分
            var idx = winMatch.Index;
            if (idx >= 5)
            {
                var prefix = llmOutput.Substring(Math.Max(0, idx - 5), 5);
                if (prefix.Contains("http") || prefix.Contains("ttps"))
                    return null; // 是 URL 残片，不是本地路径
            }
            return path;
        }

        // Unix 路径
        var unixMatch = System.Text.RegularExpressions.Regex.Match(
            llmOutput, @"\/tmp\/[^\s"")\]]+\.(?:png|jpg|jpeg|webp)",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return unixMatch.Success ? unixMatch.Value : null;
    }

    // ── Phase 4: 最终总结（纯代码，不调 LLM） ──────────────────

    private static string BuildSummary(ReportPhaseState state)
    {
        var title = state.DocumentTitle ?? "报告";
        var url = state.DocumentUrl ?? $"https://bytedance.feishu.cn/docx/{state.DocumentId}";
        var digest = ExtractDigest(state.SearchNotes);

        return $"📄 {title}\n🔗 {url}\n📌 {digest}";
    }

    private static string ExtractDigest(string? notes)
    {
        if (string.IsNullOrWhiteSpace(notes))
            return $"报告已生成，配图 {(notes == null ? 0 : 0)} 张。";

        // 取搜索笔记的前 150 字符，在句号或换行处截断
        var text = notes.Replace('\n', ' ').Trim();
        if (text.Length <= 150)
            return text;

        var cut = text.AsSpan(0, 150);
        var lastPeriod = cut.LastIndexOfAny(['。', '，', ' ', ';']);
        if (lastPeriod > 50)
            return text[..lastPeriod] + "...";

        return text[..150] + "...";
    }

    // ── 最后一棒：自然语言总结 ──────────────────────────
    // 设计原则见 FeishuWebhook：不管 PPT / Report / 自由 LLM 哪条路径，
    // 任务最后一棒都必须是 LLM 写的人话总结，不能是执行回执。
    // 带 30s 超时降级，避免 GLM-5.1 长 context 下 hang 导致最终无回复。

    private async Task<string> BuildNaturalLanguageSummaryAsync(
        string userMessage, string title, string? reportContent,
        string? documentUrl, string fallbackReceipt, CancellationToken ct)
    {
        const int summaryTimeoutSeconds = 30;
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(summaryTimeoutSeconds));

        try
        {
            var contentDigest = Truncate(reportContent ?? "(报告正文未保存)", 2000);
            var urlLine = string.IsNullOrEmpty(documentUrl) ? "" : $"\n\n📄 报告链接：{documentUrl}";

            var prompt = $"""
你刚刚为用户完成了一份分析报告。请基于以下信息，给用户写一段 150-300 字的自然语言总结。

用户原始诉求：
{Truncate(userMessage, 500)}

报告标题：{title}

报告正文（前 2000 字）：
{contentDigest}

要求：
- 第一人称"我"，告诉用户你做了什么、关键结论是什么
- 自然口语化，不要堆砌 emoji
- 不要写"已生成""已上传"这种执行回执式的播报
- 结尾用一行附上报告链接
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
            Console.WriteLine($"[ReportOrchestrator] 自然语言总结超时 (>{summaryTimeoutSeconds}s)，降级到执行回执");
            return fallbackReceipt;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ReportOrchestrator] 自然语言总结失败，降级到执行回执: {ex.Message}");
            return fallbackReceipt;
        }
    }

    // ── Phase 0: 财经行情预取 ──────────────────────────────────

    private static readonly string[] FinanceKeywords =
    [
        "财经", "行情", "股票", "a股", "大盘", "指数", "盘前", "盘后",
        "收盘", "涨幅", "跌幅", "涨停", "跌停", "市场综述", "牛市", "熊市", "港股", "美股"
    ];

    private static bool IsFinanceTopic(string message)
    {
        var lower = message.ToLowerInvariant();
        return FinanceKeywords.Any(k => lower.Contains(k));
    }

    /// <summary>
    /// 代码直接调 finance-report skill 的 fetch_quote.py 抓实时行情，返回结构化 JSON。
    /// 模式参照 PptOrchestrator 的 shell 调用：LLM 不参与命令构造，安全。
    /// shell 未注册 / skill 未安装 / 脚本缺失 / 执行失败 → 返回 null，静默降级到 web_fetch 流程。
    /// </summary>
    private async Task<string?> PrefetchMarketDataAsync(CancellationToken ct)
    {
        var shellTool = _allTools.FirstOrDefault(t => t.Name == "shell");
        if (shellTool is null)
        {
            Console.WriteLine("[ReportOrchestrator] 行情预取跳过: shell 工具未注册");
            return null;
        }

        var financeSkill = _allSkills.FirstOrDefault(s => s.Name == "finance-report");
        if (financeSkill is null)
        {
            Console.WriteLine("[ReportOrchestrator] 行情预取跳过: finance-report skill 未安装");
            return null;
        }

        var scriptPath = Path.Combine(financeSkill.Location, "scripts", "fetch_quote.py");
        if (!File.Exists(scriptPath))
        {
            Console.WriteLine($"[ReportOrchestrator] 行情预取跳过: 脚本不存在 {scriptPath}");
            return null;
        }

        try
        {
            var execArgs = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["command"] = $"python \"{scriptPath}\"",
                ["timeout_seconds"] = 30
            });
            var result = await shellTool.ExecuteAsync(execArgs, ct);
            var json = ExtractScriptOutput(result);
            if (json is null)
                Console.WriteLine($"[ReportOrchestrator] 行情预取失败(无有效JSON): {Truncate(result, 200)}");
            return json;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ReportOrchestrator] 行情预取异常: {ex.Message}");
            return null;
        }
    }

    /// <summary>从 ShellTool 输出（首行 "[exit: 0]"，其后跟 stdout）中提取脚本的 JSON 输出。</summary>
    private static string? ExtractScriptOutput(string shellResult)
    {
        var nlIdx = shellResult.IndexOf('\n');
        if (nlIdx < 0) return null;
        if (!shellResult[..nlIdx].Contains("exit: 0")) return null;

        var output = shellResult[(nlIdx + 1)..].Trim();
        var stderrIdx = output.IndexOf("[stderr]:", StringComparison.Ordinal);
        if (stderrIdx >= 0) output = output[..stderrIdx].Trim();
        return output.StartsWith('[') ? output : null;
    }

    // ── 辅助方法 ──────────────────────────────────────────────

    private static string BuildSourcesBlock(IReadOnlyList<SourceLink> links)
    {
        if (links.Count == 0)
            return "。（无搜索来源）";

        // lark-cli 的 markdown 解析器不支持 [text](url) 转飞书超链接，
        // 直接输出 URL 让飞书自动识别为可点击链接
        var sb = new StringBuilder("：\n");
        foreach (var link in links)
            sb.AppendLine($"  - {link.Title}: {link.Url}");
        return sb.ToString().TrimEnd();
    }

    private AgentRuntime CreatePhaseRuntime(
        IReadOnlyList<ITool> tools, IReadOnlyList<IToolHook> hooks, int maxIterations,
        int? overrideMaxHistoryTurns = null)
    {
        // maxExposure 必须为 OnDemand：image_gen 的 Exposure = OnDemand，
        // 若用默认 Direct 会被 AgentRuntime 的工具过滤（t.Exposure <= maxExposure）排除，
        // 导致 Phase 2c 封面图、Phase 3 配图都看不到 image_gen，LLM 只能回复"没有图片生成工具"。
        // 每个 Phase 已显式传入 phaseTools 子集，不会因此误暴露 goal/task/mcp 等其他 OnDemand 工具。
        return new AgentRuntime(
            _chatClient, tools, _baseSystemPrompt, hooks,
            maxHistoryTurns: overrideMaxHistoryTurns ?? _maxHistoryTurns,
            maxIterations: maxIterations,
            compactionPolicy: _compactionPolicy,
            maxExposure: ToolExposure.OnDemand);
    }

    private static string? ExtractFirstHeading(string markdown)
    {
        foreach (var line in markdown.Split('\n'))
        {
            var trimmed = line.TrimStart();
            if (trimmed.StartsWith("# "))
                return trimmed[2..].Trim();
            if (trimmed.StartsWith("## "))
                return trimmed[3..].Trim();
        }
        return null;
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

    private static string Truncate(string value, int maxLength)
        => value.Length <= maxLength ? value : value[..maxLength] + "...";

    /// <summary>
    /// 剥离文本中的飞书文档 URL，避免历史会话残留的 doc URL（往往是空文档）
    /// 被 Phase 2 LLM 当参考源塞进新报告。
    /// 匹配：https://[xxx.]feishu.cn/(docx|wiki|sheets|base|drive)/xxx 等。
    /// </summary>
    private static string StripFeishuUrls(string? text)
    {
        if (string.IsNullOrEmpty(text)) return text ?? string.Empty;

        return Regex.Replace(text,
            @"https?://(?:[a-z0-9-]+\.)*(?:feishu\.cn|feishu\.net|larksuite\.com|bytedance\.net)/(?:docx|wiki|sheets|base|drive|docs)/[A-Za-z0-9]+[^\s)\]]*",
            "[已移除飞书文档链接]",
            RegexOptions.IgnoreCase);
    }

}
