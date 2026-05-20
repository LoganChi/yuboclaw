using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Yubo.AI.Claw;

/// <summary>
/// 子 Agent 委派工具。AI 调用 delegate_agent 将子任务委派给配置好的子 Agent。
/// 子 Agent 使用独立的 system prompt 和受限的工具集，运行在一个新的 Session 中。
/// 支持深度限制防止无限递归。
/// </summary>
public sealed class DelegateTool : ITool
{
    private readonly IChatClient _chatClient;
    private readonly Dictionary<string, AgentProfile> _profiles;
    private readonly DelegationConfig _config;
    private readonly IReadOnlyList<ITool> _allTools;

    public DelegateTool(
        IChatClient chatClient,
        IReadOnlyList<AgentProfile> profiles,
        DelegationConfig config,
        IReadOnlyList<ITool>? allTools = null)
    {
        _chatClient = chatClient;
        _profiles = profiles.ToDictionary(p => p.Name);
        _config = config;
        _allTools = allTools ?? [];
    }

    public string Name => "delegate_agent";
    public string Description => "Delegate a task to a sub-agent with a specialized profile. Specify the agent name and task description.";
    public string ParameterSchema => """
        {
            "type": "object",
            "properties": {
                "agent": {
                    "type": "string",
                    "description": "The name of the sub-agent profile to use"
                },
                "task": {
                    "type": "string",
                    "description": "The task description to delegate"
                }
            },
            "required": ["agent", "task"]
        }
        """;

    public ValueTask<string> ExecuteAsync(string argumentsJson, CancellationToken ct)
    {
        return ExecuteAsync(argumentsJson, ct, currentDepth: 0);
    }

    public async ValueTask<string> ExecuteAsync(string argumentsJson, CancellationToken ct, int currentDepth = 0)
    {
        if (currentDepth >= _config.MaxDepth)
        {
            return $"Error: Max delegation depth ({_config.MaxDepth}) reached. Cannot delegate further.";
        }

        string? agentName = null;
        string? task = null;

        try
        {
            using var doc = JsonDocument.Parse(argumentsJson);
            if (doc.RootElement.TryGetProperty("agent", out var agentEl))
                agentName = agentEl.GetString();
            if (doc.RootElement.TryGetProperty("task", out var taskEl))
                task = taskEl.GetString();
        }
        catch
        {
            return "Error: Invalid arguments format.";
        }

        if (string.IsNullOrWhiteSpace(agentName))
            return "Error: 'agent' parameter is required.";

        if (!_profiles.TryGetValue(agentName, out var profile))
            return $"Error: Agent profile '{agentName}' not found.";

        if (string.IsNullOrWhiteSpace(task))
            return "Error: 'task' parameter is required.";

        // 构建子 Agent 的工具集（按 profile 过滤）
        var subTools = BuildSubAgentTools(profile, _allTools);

        // 创建子 AgentRuntime
        var subRuntime = new AgentRuntime(
            _chatClient,
            subTools,
            profile.SystemPrompt,
            hooks: [],
            maxHistoryTurns: profile.MaxHistoryTurns);

        // 创建子 Session
        var subSession = new Session("delegation", agentName);

        try
        {
            var result = await subRuntime.RunAsync(subSession, task, ct);
            return result;
        }
        catch (Exception ex)
        {
            return $"Error: Sub-agent '{agentName}' failed: {ex.Message}";
        }
    }

    /// <summary>
    /// 根据 profile 的 AllowedTools 过滤出子 Agent 可用的工具。
    /// 如果 AllowedTools 为空，子 Agent 不携带任何工具。
    /// </summary>
    public List<ITool> BuildSubAgentTools(AgentProfile profile, IReadOnlyList<ITool> availableTools)
    {
        if (profile.AllowedTools.Length == 0)
            return [];

        var allowedSet = new HashSet<string>(profile.AllowedTools, StringComparer.Ordinal);
        return availableTools.Where(t => allowedSet.Contains(t.Name)).ToList();
    }
}
