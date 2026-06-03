namespace Yubo.AI.Claw;

public sealed class McpSelector
{
    private const int ScoreThreshold = 2;

    private static readonly Dictionary<string, string[]> ServerHints = new(StringComparer.OrdinalIgnoreCase)
    {
        ["feishu"] = ["feishu", "lark", "飞书", "文档", "多维表格", "云文档", "doc", "sheet"],
        ["browser"] = ["browser", "网页", "页面", "截图", "dom", "localhost", "http", "site"],
        ["calendar"] = ["calendar", "schedule", "meeting", "日程", "会议", "提醒", "排期"],
        ["github"] = ["github", "pull request", "pr", "issue", "仓库", "提交", "commit"],
        ["filesystem"] = ["file", "filesystem", "目录", "文件", "路径", "workspace"]
    };

    public McpSelectionResult SelectCapabilities(
        TurnContextRequest request,
        CapabilityCatalog catalog,
        IReadOnlyDictionary<string, bool>? serverOverrides = null)
    {
        var capabilities = catalog.Descriptors
            .Where(d => d.Kind is CapabilityKind.McpServer or CapabilityKind.McpTool)
            .OrderBy(d => d.Name, StringComparer.Ordinal)
            .ToList();

        if (capabilities.Count == 0)
            return new McpSelectionResult { Capabilities = [], Decisions = [] };

        var normalizedOverrides = serverOverrides is null
            ? new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, bool>(serverOverrides, StringComparer.OrdinalIgnoreCase);

        var currentMessage = request.Message.ToLowerInvariant();
        var goalDescription = (request.GoalDescription ?? "").ToLowerInvariant();
        var sessionNote = (request.SessionPromptNote ?? "").ToLowerInvariant();
        var recentMessages = request.RecentUserMessages
            .Select(message => message.ToLowerInvariant())
            .ToList();
        var recentActivatedMcp = request.RecentActivatedMcpCapabilities
            .Select(name => name.ToLowerInvariant())
            .ToList();

        var selected = new List<CapabilityDescriptor>();
        var decisions = new List<TurnContextDecision>();

        foreach (var capability in capabilities)
        {
            var serverName = GetServerName(capability);
            if (normalizedOverrides.TryGetValue(serverName, out var enabled) && !enabled)
            {
                decisions.Add(CreateDecision(capability.Name, "exclude", $"prompt profile disabled MCP server '{serverName}'"));
                continue;
            }

            var reasons = new List<string>();
            var score = 0;

            if (normalizedOverrides.TryGetValue(serverName, out enabled) && enabled)
            {
                score += 100;
                reasons.Add("prompt profile explicitly enabled this MCP server");
            }

            score += ScoreCapability(
                capability,
                currentMessage,
                goalDescription,
                sessionNote,
                recentMessages,
                recentActivatedMcp,
                reasons);

            if (score >= ScoreThreshold)
            {
                selected.Add(capability);
                decisions.Add(CreateDecision(capability.Name, "index", string.Join("; ", reasons)));
            }
            else
            {
                decisions.Add(CreateDecision(
                    capability.Name,
                    "exclude",
                    reasons.Count == 0
                        ? "no MCP routing signal from message, goal, session note, recent context, or profile"
                        : $"signals too weak for MCP routing (score={score}): {string.Join("; ", reasons)}"));
            }
        }

        return new McpSelectionResult
        {
            Capabilities = selected,
            Decisions = decisions
        };
    }

    private static int ScoreCapability(
        CapabilityDescriptor capability,
        string currentMessage,
        string goalDescription,
        string sessionNote,
        IReadOnlyList<string> recentMessages,
        IReadOnlyList<string> recentActivatedMcp,
        List<string> reasons)
    {
        var score = 0;
        var serverName = GetServerName(capability);

        if (ContainsText(currentMessage, serverName))
        {
            score += 3;
            reasons.Add("user message mentioned MCP server name");
        }

        if (ContainsText(goalDescription, serverName))
        {
            score += 2;
            reasons.Add("goal description mentioned MCP server name");
        }

        var keywords = GetKeywords(serverName, capability);
        if (MatchesAny(keywords, currentMessage))
        {
            score += capability.Kind == CapabilityKind.McpTool ? 4 : 3;
            reasons.Add(capability.Kind == CapabilityKind.McpTool
                ? "user message matched MCP tool keywords"
                : "user message matched MCP server keywords");
        }

        if (!string.IsNullOrWhiteSpace(goalDescription) && MatchesAny(keywords, goalDescription))
        {
            score += capability.Kind == CapabilityKind.McpTool ? 3 : 2;
            reasons.Add(capability.Kind == CapabilityKind.McpTool
                ? "goal description matched MCP tool keywords"
                : "goal description matched MCP server keywords");
        }

        if (!string.IsNullOrWhiteSpace(sessionNote) && MatchesAny(keywords, sessionNote))
        {
            score += 1;
            reasons.Add("session prompt note matched MCP keywords");
        }

        if (recentMessages.Any(message => MatchesAny(keywords, message) || ContainsText(message, serverName)))
        {
            score += 1;
            reasons.Add("recent user context referenced MCP capability");
        }

        if (recentActivatedMcp.Any(name =>
                ContainsText(name, capability.Name) ||
                ContainsText(name, serverName) ||
                ContainsText(capability.Name.ToLowerInvariant(), name)))
        {
            score += capability.Kind == CapabilityKind.McpTool ? 2 : 1;
            reasons.Add("MCP capability was recently activated in this session");
        }

        return score;
    }

    private static string GetServerName(CapabilityDescriptor capability)
    {
        if (capability.Id.StartsWith("mcp_server:", StringComparison.Ordinal))
            return capability.Id["mcp_server:".Length..];

        if (capability.Id.StartsWith("mcp_tool:", StringComparison.Ordinal))
        {
            var payload = capability.Id["mcp_tool:".Length..];
            var separator = payload.IndexOf(':');
            return separator > 0 ? payload[..separator] : capability.Name;
        }

        return capability.Name;
    }

    private static IReadOnlyList<string> GetKeywords(string serverName, CapabilityDescriptor capability)
    {
        var keywords = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { serverName, capability.Name };

        foreach (var tag in capability.Tags)
            keywords.Add(tag);

        foreach (var trigger in capability.Triggers)
            keywords.Add(trigger);

        foreach (var hint in ServerHints)
        {
            if (serverName.Contains(hint.Key, StringComparison.OrdinalIgnoreCase))
            {
                foreach (var keyword in hint.Value)
                    keywords.Add(keyword);
            }
        }

        if (capability.Kind == CapabilityKind.McpTool && capability.Name.Contains('.', StringComparison.Ordinal))
            keywords.Add(capability.Name[(capability.Name.IndexOf('.') + 1)..]);

        return keywords.ToList();
    }

    private static TurnContextDecision CreateDecision(string target, string action, string reason)
    {
        return new TurnContextDecision
        {
            Category = "mcp",
            Target = target,
            Action = action,
            Reason = reason
        };
    }

    private static bool MatchesAny(IEnumerable<string> keywords, string text)
    {
        foreach (var keyword in keywords)
        {
            if (!string.IsNullOrWhiteSpace(keyword) && text.Contains(keyword.ToLowerInvariant(), StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    private static bool ContainsText(string source, string candidate)
    {
        return !string.IsNullOrWhiteSpace(source)
               && !string.IsNullOrWhiteSpace(candidate)
               && source.Contains(candidate.ToLowerInvariant(), StringComparison.Ordinal);
    }
}
