namespace Yubo.AI.Claw;

public sealed class PromptModuleSelector
{
    private const int ScoreThreshold = 2;

    private static readonly string[] WeakFollowUpKeywords =
    [
        "continue", "继续", "接着", "然后", "下一步"
    ];

    private static readonly Dictionary<string, string[]> ModuleKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["report-flow"] =
        [
            "report", "brief", "summary", "日报", "周报", "报告", "摘要", "分析报告"
        ],
        ["data-sources"] =
        [
            "source", "citation", "reference", "link", "引用", "来源", "参考资料", "链接"
        ],
        ["image-gen"] =
        [
            "image", "illustration", "poster", "cover", "配图", "图片", "图像", "生图", "封面"
        ],
        ["insert-media"] =
        [
            "insert media", "insert image", "caption", "插图", "插入图片", "插入配图", "文档配图"
        ]
    };

    public PromptModuleSelectionResult Select(
        TurnContextRequest request,
        IReadOnlyList<PromptModuleDefinition> promptModules,
        IReadOnlyList<SkillDefinition> selectedSkills,
        IReadOnlyList<ITool> selectedTools,
        IReadOnlyList<CapabilityDescriptor> selectedMcpCapabilities)
    {
        if (promptModules.Count == 0)
            return new PromptModuleSelectionResult { PromptModules = [], Decisions = [] };

        var currentMessage = Normalize(request.Message);
        var goalDescription = Normalize(request.GoalDescription);
        var sessionNote = Normalize(request.SessionPromptNote);
        var recentMessages = request.RecentUserMessages.Select(Normalize).ToList();
        var selectedSkillNames = selectedSkills.Select(skill => Normalize(skill.Name)).ToList();
        var selectedToolNames = selectedTools.Select(tool => Normalize(tool.Name)).ToList();
        var selectedMcpNames = selectedMcpCapabilities.Select(capability => Normalize(capability.Name)).ToList();
        var isWeakFollowUp = IsWeakFollowUp(currentMessage);

        var selected = new List<PromptModuleDefinition>();
        var decisions = new List<TurnContextDecision>();

        foreach (var module in promptModules)
        {
            var reasons = new List<string>();
            var score = ScoreModule(
                module,
                request,
                currentMessage,
                goalDescription,
                sessionNote,
                recentMessages,
                selectedSkillNames,
                selectedToolNames,
                selectedMcpNames,
                isWeakFollowUp,
                reasons);

            if (score >= ScoreThreshold)
            {
                selected.Add(module);
                decisions.Add(CreateDecision(module.Name, "include", string.Join("; ", reasons)));
            }
            else
            {
                decisions.Add(CreateDecision(
                    module.Name,
                    "exclude",
                    reasons.Count == 0
                        ? "no strong routing signal from message, goal, session note, selected capabilities, or recent context"
                        : $"signals too weak for prompt module inclusion (score={score}): {string.Join("; ", reasons)}"));
            }
        }

        return new PromptModuleSelectionResult
        {
            PromptModules = selected,
            Decisions = decisions
        };
    }

    private static int ScoreModule(
        PromptModuleDefinition module,
        TurnContextRequest request,
        string currentMessage,
        string goalDescription,
        string sessionNote,
        IReadOnlyList<string> recentMessages,
        IReadOnlyList<string> selectedSkillNames,
        IReadOnlyList<string> selectedToolNames,
        IReadOnlyList<string> selectedMcpNames,
        bool isWeakFollowUp,
        List<string> reasons)
    {
        var score = 0;
        var keywords = GetKeywords(module);

        void Add(int points, string reason)
        {
            score += points;
            reasons.Add(reason);
        }

        if (ContainsAny(currentMessage, keywords))
            Add(3, "user message matched module keywords");

        if (ContainsAny(goalDescription, keywords))
            Add(2, "goal description matched module keywords");

        if (ContainsAny(sessionNote, keywords))
            Add(1, "session prompt note matched module keywords");

        if (recentMessages.Any(message => ContainsAny(message, keywords)))
            Add(1, "recent user context matched module keywords");

        if (selectedSkillNames.Any(name => ContainsAny(name, keywords)))
            Add(1, "selected skills aligned with module intent");

        switch (module.Name)
        {
            case "report-flow":
                if (selectedToolNames.Contains("web_search") || selectedToolNames.Contains("web_fetch"))
                    Add(2, "selected tools indicate report research workflow");
                if (selectedToolNames.Contains("image_gen") || selectedToolNames.Contains("feishu_cli"))
                    Add(2, "selected tools indicate report publishing workflow");
                if (request.GoalState is GoalState.Active && !string.IsNullOrWhiteSpace(goalDescription))
                    Add(1, "active goal can benefit from structured report workflow");
                break;

            case "data-sources":
                if (selectedToolNames.Contains("web_search") || selectedToolNames.Contains("web_fetch"))
                    Add(3, "selected tools can introduce external data sources");
                if (selectedMcpNames.Any(name => name.Contains("browser", StringComparison.Ordinal)))
                    Add(1, "selected MCP capabilities can introduce external sources");
                break;

            case "image-gen":
                if (selectedToolNames.Contains("image_gen"))
                    Add(4, "image generation tool is selected for this turn");
                break;

            case "insert-media":
                if (selectedToolNames.Contains("feishu_cli"))
                    Add(3, "Feishu CLI is selected for media insertion workflow");
                if (selectedToolNames.Contains("image_gen"))
                    Add(2, "image generation tool is selected for this turn");
                if (selectedMcpNames.Any(name => name.Contains("feishu", StringComparison.Ordinal)))
                    Add(1, "selected MCP capabilities indicate document media workflow");
                break;
        }

        if (isWeakFollowUp && module.Name is "report-flow" or "data-sources")
        {
            if (selectedToolNames.Contains("web_search") || selectedToolNames.Contains("web_fetch"))
                Add(1, "weak follow-up continues an active research workflow");
        }

        return score;
    }

    private static IReadOnlyList<string> GetKeywords(PromptModuleDefinition module)
    {
        var keywords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            module.Name
        };

        if (ModuleKeywords.TryGetValue(module.Name, out var mapped))
        {
            foreach (var keyword in mapped)
                keywords.Add(keyword);
        }

        return keywords.ToList();
    }

    private static bool IsWeakFollowUp(string message)
    {
        if (string.IsNullOrWhiteSpace(message) || message.Length > 16)
            return false;

        return ContainsAny(message, WeakFollowUpKeywords);
    }

    private static bool ContainsAny(string text, IEnumerable<string> keywords)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;

        foreach (var keyword in keywords)
        {
            var normalized = Normalize(keyword);
            if (!string.IsNullOrWhiteSpace(normalized) && text.Contains(normalized, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    private static string Normalize(string? value)
        => value?.Trim().ToLowerInvariant() ?? "";

    private static TurnContextDecision CreateDecision(string target, string action, string reason)
    {
        return new TurnContextDecision
        {
            Category = "prompt_module",
            Target = target,
            Action = action,
            Reason = reason
        };
    }
}
