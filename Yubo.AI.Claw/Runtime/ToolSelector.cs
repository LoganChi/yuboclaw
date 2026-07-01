namespace Yubo.AI.Claw;

public sealed class ToolSelector
{
    private const int OnDemandScoreThreshold = 2;

    private static readonly string[] FollowUpKeywords =
    [
        "continue", "继续", "接着", "然后", "下一步", "继续做", "继续开发"
    ];

    private static readonly string[] GoalCreateKeywords =
    [
        "goal", "目标", "长期任务", "持续任务", "自动继续", "继续推进"
    ];

    private static readonly string[] GoalStatusKeywords =
    [
        "goal", "目标", "进度", "状态", "status", "progress"
    ];

    private static readonly string[] GoalUpdateKeywords =
    [
        "complete", "完成", "done", "blocked", "卡住", "阻塞", "无法继续"
    ];

    private static readonly string[] ShellKeywords =
    [
        "shell", "command", "cmd", "powershell", "bash", "terminal", "console",
        "命令", "终端", "执行", "运行", "脚本"
    ];

    private static readonly string[] ProcessKeywords =
    [
        "process", "后台", "background", "server", "dev server", "log", "日志",
        "poll", "wait", "kill", "启动", "停止", "进程"
    ];

    private static readonly string[] WriteFileKeywords =
    [
        "write file", "write_file", "create file", "edit file", "patch", "apply_patch",
        "写文件", "改文件", "修改文件", "创建文件", "编辑文件", "保存文件", "落盘"
    ];

    private static readonly string[] WebFetchKeywords =
    [
        "url", "link", "fetch", "网页", "页面", "链接", "抓取", "打开网页", "读取网页"
    ];

    private static readonly string[] WebSearchKeywords =
    [
        "search", "web search", "google", "bing", "lookup", "find",
        "搜索", "查询", "查一下", "查找", "检索", "最新", "新闻"
    ];

    private static readonly string[] MemoryKeywords =
    [
        "memory", "记忆", "记住", "偏好", "note", "长期记忆"
    ];

    private static readonly string[] MemorySearchKeywords =
    [
        "memory search", "search memory", "回忆", "搜索记忆", "之前说过", "历史偏好"
    ];

    private static readonly string[] MemoryGetKeywords =
    [
        "memory get", "list memory", "列出记忆", "读取记忆", "有哪些记忆", "记忆 key"
    ];

    private static readonly string[] TodoKeywords =
    [
        "todo", "待办", "任务规划", "拆解任务", "下一项任务"
    ];

    private static readonly string[] TaskListKeywords =
    [
        "task list", "list tasks", "查看任务", "任务列表", "当前任务", "有哪些任务"
    ];

    private static readonly string[] TaskOutputKeywords =
    [
        "task output", "task result", "查看输出", "任务输出", "任务结果", "输出日志"
    ];

    private static readonly string[] TaskStopKeywords =
    [
        "task stop", "kill task", "stop task", "停止任务", "终止任务", "杀掉任务"
    ];

    private static readonly string[] ImageGenKeywords =
    [
        "image", "illustration", "poster", "cover", "图片", "图像", "插图", "海报", "封面", "生成图"
    ];

    private static readonly string[] ReportContextKeywords =
    [
        "report", "brief", "summary", "日报", "周报", "报告", "摘要", "分析报告",
        "分析", "研报", "研究", "行业", "市场", "个股", "股票", "行情"
    ];

    private static readonly string[] FeishuKeywords =
    [
        "feishu", "lark", "doc", "wiki", "sheet", "飞书", "文档", "多维表格", "云文档"
    ];

    private static readonly string[] McpKeywords =
    [
        "mcp", "model context protocol", "browser", "calendar", "github", "filesystem",
        "飞书", "文档", "截图", "网页", "日程", "仓库"
    ];

    public ToolSelectionResult SelectTools(
        TurnContextRequest request,
        IReadOnlyList<ITool> tools,
        IReadOnlyDictionary<string, string>? exposureOverrides = null,
        IReadOnlyList<CapabilityDescriptor>? selectedMcpCapabilities = null)
    {
        var visibleTools = new List<ITool>();
        var decisions = new List<TurnContextDecision>();
        var recentActivatedTools = new HashSet<string>(request.RecentActivatedTools, StringComparer.OrdinalIgnoreCase);
        var signalContext = BuildSignalContext(request);
        var hasSelectedMcpCapabilities = selectedMcpCapabilities is { Count: > 0 };

        foreach (var tool in tools)
        {
            var exposure = GetEffectiveExposure(tool, exposureOverrides);
            var visible = false;
            string reason;

            if (exposure == ToolExposure.Hidden)
            {
                reason = "effective exposure is hidden, so the tool stays internal";
            }
            else if (exposure > request.MaxToolExposure)
            {
                reason = $"effective exposure {exposure} exceeds request limit {request.MaxToolExposure}";
            }
            else if (exposure == ToolExposure.Direct)
            {
                visible = true;
                reason = $"direct tool is visible within request limit {request.MaxToolExposure}";

                if (recentActivatedTools.Contains(tool.Name))
                    reason += "; tool was recently activated in this session";
            }
            else
            {
                var signal = EvaluateOnDemandSignals(tool, request, signalContext, recentActivatedTools, hasSelectedMcpCapabilities);
                visible = signal.Score >= OnDemandScoreThreshold;
                reason = visible
                    ? $"on-demand routing signals matched (score={signal.Score}): {string.Join("; ", signal.Reasons)}"
                    : signal.Reasons.Count == 0
                        ? "no routing signal from message, goal, session note, recent context, or recent capabilities"
                        : $"signals too weak for on-demand exposure (score={signal.Score}): {string.Join("; ", signal.Reasons)}";
            }

            if (visible)
                visibleTools.Add(tool);

            decisions.Add(new TurnContextDecision
            {
                Category = "tool",
                Target = tool.Name,
                Action = visible ? "expose" : "hide",
                Reason = reason
            });
        }

        return new ToolSelectionResult
        {
            VisibleTools = visibleTools,
            Decisions = decisions
        };
    }

    private static ToolSignal EvaluateOnDemandSignals(
        ITool tool,
        TurnContextRequest request,
        SignalContext context,
        HashSet<string> recentActivatedTools,
        bool hasSelectedMcpCapabilities)
    {
        var reasons = new List<string>();
        var score = 0;
        var hasTrackedGoal = request.GoalState is not null and not GoalState.Complete;

        void Add(int points, string reason)
        {
            score += points;
            reasons.Add(reason);
        }

        if (string.Equals(tool.Name, "ask_user", StringComparison.OrdinalIgnoreCase))
        {
            Add(100, "collaboration tool remains available for ambiguity resolution");
            return new ToolSignal(score, reasons);
        }

        if (recentActivatedTools.Contains(tool.Name))
        {
            Add(
                context.IsWeakFollowUp ? 3 : 1,
                context.IsWeakFollowUp
                    ? "weak follow-up continues a recently activated tool"
                    : "tool was recently activated in this session");
        }

        switch (tool.Name)
        {
            case "create_goal":
                if (!hasTrackedGoal)
                    score += AddKeywordSignals(reasons, context, GoalCreateKeywords, "goal creation");
                break;

            case "get_goal":
                if (hasTrackedGoal)
                    Add(100, "goal is active for this session");
                else
                    score += AddKeywordSignals(reasons, context, GoalStatusKeywords, "goal status");
                break;

            case "update_goal":
                if (hasTrackedGoal)
                    Add(100, "goal is active for this session");
                else
                    score += AddKeywordSignals(reasons, context, GoalUpdateKeywords, "goal update");
                break;

            case "shell":
                score += AddKeywordSignals(reasons, context, ShellKeywords, "shell");
                break;

            case "process":
                score += AddKeywordSignals(reasons, context, ProcessKeywords, "process");
                break;

            case "write_file":
                score += AddKeywordSignals(reasons, context, WriteFileKeywords, "file mutation");
                break;

            case "web_fetch":
                if (LooksLikeUrl(context.CurrentMessage))
                    Add(4, "user message included a URL");
                score += AddKeywordSignals(reasons, context, WebFetchKeywords, "web fetch");
                // 行情/研报/分析上下文必然需要 web_fetch
                // stock-data、quant-analyst、macro-sentinel 三个 skill 都依赖它，
                // 但 frontmatter 没有声明 requires_tools，ToolSelector 单凭 WebFetchKeywords
                // 关键词（url/link/fetch/网页/链接/抓取）漏掉"股价/A股/行情/分析"等措辞，
                // 导致这些 skill 被注入到 prompt 后 LLM 仍调不出 web_fetch。
                if (ContainsAny(context.CurrentMessage, ReportContextKeywords)
                    || context.RecentMessages.Any(m => ContainsAny(m, ReportContextKeywords))
                    || ContainsAny(context.SessionNote, ReportContextKeywords))
                {
                    score += 3;
                    reasons.Add("report/analysis context implies web fetch");
                }
                break;

            case "web_search":
                score += AddKeywordSignals(reasons, context, WebSearchKeywords, "web search");
                break;

            case "memory":
                score += AddKeywordSignals(reasons, context, MemoryKeywords, "memory");
                break;

            case "memory_search":
                score += AddKeywordSignals(reasons, context, MemorySearchKeywords, "memory search");
                break;

            case "memory_get":
                score += AddKeywordSignals(reasons, context, MemoryGetKeywords, "memory retrieval");
                break;

            case "todo":
                score += AddKeywordSignals(reasons, context, TodoKeywords, "todo");
                break;

            case "task_list":
                score += AddKeywordSignals(reasons, context, TaskListKeywords, "task list");
                break;

            case "task_output":
                score += AddKeywordSignals(reasons, context, TaskOutputKeywords, "task output");
                break;

            case "task_stop":
                score += AddKeywordSignals(reasons, context, TaskStopKeywords, "task stop");
                break;

            case "image_gen":
                score += AddKeywordSignals(reasons, context, ImageGenKeywords, "image generation");
                // 报告/分析上下文：报告流程总是需要配图
                if (ContainsAny(context.CurrentMessage, ReportContextKeywords)
                    || context.RecentMessages.Any(m => ContainsAny(m, ReportContextKeywords))
                    || ContainsAny(context.SessionNote, ReportContextKeywords))
                {
                    score += 3;
                    reasons.Add("report/analysis context implies image generation");
                }
                break;

            case "feishu_cli":
                score += AddKeywordSignals(reasons, context, FeishuKeywords, "Feishu CLI");
                // 报告/分析上下文：报告流程需要创建飞书文档
                if (ContainsAny(context.CurrentMessage, ReportContextKeywords)
                    || context.RecentMessages.Any(m => ContainsAny(m, ReportContextKeywords))
                    || ContainsAny(context.SessionNote, ReportContextKeywords))
                {
                    score += 3;
                    reasons.Add("report/analysis context implies feishu doc creation");
                }
                break;

            case "mcp":
                if (hasSelectedMcpCapabilities)
                    Add(100, "MCP capabilities were selected for this turn");

                if (request.RecentActivatedMcpCapabilities.Count > 0 && context.IsWeakFollowUp)
                    Add(3, "weak follow-up continues recently activated MCP capabilities");

                score += AddKeywordSignals(reasons, context, McpKeywords, "MCP");
                break;
        }

        return new ToolSignal(score, reasons);
    }

    private static int AddKeywordSignals(
        List<string> reasons,
        SignalContext context,
        IReadOnlyList<string> keywords,
        string label)
    {
        var score = 0;

        if (ContainsAny(context.CurrentMessage, keywords))
        {
            score += 3;
            reasons.Add($"user message matched {label} keywords");
        }

        if (ContainsAny(context.GoalDescription, keywords))
        {
            score += 1;
            reasons.Add($"goal description matched {label} keywords");
        }

        if (ContainsAny(context.SessionNote, keywords))
        {
            score += 1;
            reasons.Add($"session prompt note matched {label} keywords");
        }

        if (context.RecentMessages.Any(message => ContainsAny(message, keywords)))
        {
            score += 1;
            reasons.Add($"recent user context matched {label} keywords");
        }

        if (context.RecentSkills.Any(skill => ContainsAny(skill, keywords)))
        {
            score += 1;
            reasons.Add($"recently activated skills matched {label} keywords");
        }

        return score;
    }

    private static ToolExposure GetEffectiveExposure(
        ITool tool,
        IReadOnlyDictionary<string, string>? exposureOverrides)
    {
        if (exposureOverrides is null || !exposureOverrides.TryGetValue(tool.Name, out var raw))
            return tool.Exposure;

        return raw.Trim().ToLowerInvariant() switch
        {
            "direct" => ToolExposure.Direct,
            "ondemand" => ToolExposure.OnDemand,
            "hidden" => ToolExposure.Hidden,
            _ => tool.Exposure
        };
    }

    private static SignalContext BuildSignalContext(TurnContextRequest request)
    {
        var currentMessage = Normalize(request.Message);
        return new SignalContext(
            currentMessage,
            Normalize(request.GoalDescription),
            Normalize(request.SessionPromptNote),
            request.RecentUserMessages.Select(Normalize).ToList(),
            request.RecentActivatedSkills.Select(Normalize).ToList(),
            IsWeakFollowUp(currentMessage));
    }

    private static bool IsWeakFollowUp(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return false;

        if (message.Length > 16)
            return false;

        return ContainsAny(message, FollowUpKeywords);
    }

    private static bool LooksLikeUrl(string message)
    {
        return message.Contains("http://", StringComparison.Ordinal)
               || message.Contains("https://", StringComparison.Ordinal)
               || message.Contains("www.", StringComparison.Ordinal);
    }

    private static bool ContainsAny(string text, IEnumerable<string> keywords)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;

        foreach (var keyword in keywords)
        {
            var normalizedKeyword = Normalize(keyword);
            if (!string.IsNullOrWhiteSpace(normalizedKeyword)
                && text.Contains(normalizedKeyword, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static string Normalize(string? value)
        => value?.Trim().ToLowerInvariant() ?? "";

    private sealed record SignalContext(
        string CurrentMessage,
        string GoalDescription,
        string SessionNote,
        IReadOnlyList<string> RecentMessages,
        IReadOnlyList<string> RecentSkills,
        bool IsWeakFollowUp);

    private sealed record ToolSignal(int Score, IReadOnlyList<string> Reasons);
}
