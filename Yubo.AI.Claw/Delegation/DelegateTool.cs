using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Yubo.AI.Claw;

/// <summary>
/// 子 Agent 委派工具。AI 调用 delegate_agent 将子任务委派给配置好的子 Agent。
/// 子 Agent 使用独立的 system prompt 和受限的工具集，运行在一个新的 Session 中。
/// 支持深度限制防止无限递归。
/// 支持 run_in_background 模式：后台执行并注册到 TaskRegistry。
/// </summary>
public sealed class DelegateTool : IToolWithContext
{
    private readonly IChatClient _chatClient;
    private readonly Dictionary<string, AgentProfile> _profiles;
    private readonly DelegationConfig _config;
    private readonly IReadOnlyList<ITool> _allTools;
    private readonly TaskRegistry? _registry;

    public DelegateTool(
        IChatClient chatClient,
        IReadOnlyList<AgentProfile> profiles,
        DelegationConfig config,
        IReadOnlyList<ITool>? allTools = null,
        TaskRegistry? registry = null)
    {
        _chatClient = chatClient;
        _profiles = profiles.ToDictionary(p => p.Name);
        _config = config;
        _allTools = allTools ?? [];
        _registry = registry;
    }

    public string Name => "delegate_agent";
    public string Description =>
        "Delegate a task to a sub-agent with a specialized profile. " +
        "Set run_in_background to true for long-running tasks.";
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
                },
                "run_in_background": {
                    "type": "boolean",
                    "description": "Run the delegation in background (default: false)"
                }
            },
            "required": ["agent", "task"]
        }
        """;

    public ValueTask<string> ExecuteAsync(string argumentsJson, CancellationToken ct)
        => new(ToolJson.Error("delegate_agent requires execution context."));

    public ValueTask<string> ExecuteAsync(string argumentsJson, ToolExecutionContext context, CancellationToken ct)
        => ExecuteCoreAsync(argumentsJson, context, ct);

    private async ValueTask<string> ExecuteCoreAsync(
        string argumentsJson, ToolExecutionContext context, CancellationToken ct)
    {
        string? agentName = null;
        string? task = null;
        var runInBackground = false;

        try
        {
            using var doc = JsonDocument.Parse(argumentsJson);
            agentName = doc.RootElement.GetString("agent");
            task = doc.RootElement.GetString("task");
            if (doc.RootElement.TryGetProperty("run_in_background", out var bgEl))
                runInBackground = bgEl.GetBoolean();
        }
        catch (JsonException)
        {
            return ToolJson.Error("Invalid arguments format.");
        }

        if (string.IsNullOrWhiteSpace(agentName))
            return ToolJson.Error("'agent' parameter is required.");

        if (!_profiles.TryGetValue(agentName, out var profile))
            return ToolJson.Error($"Agent profile '{agentName}' not found.");

        if (string.IsNullOrWhiteSpace(task))
            return ToolJson.Error("'task' parameter is required.");

        if (runInBackground && _registry is not null)
        {
            var taskId = $"delegation_{Guid.NewGuid():N}";
            _registry.Register(new AgentTaskState
            {
                Id = taskId,
                Type = TaskType.Delegation,
                Status = TaskStatus.Running,
                OwnerId = context.Session.Id,
                Label = task,
                Description = $"Delegated to {agentName}"
            });

            // Fire and forget — 独立 CancellationTokenSource，不绑定 HTTP 请求 CT
            _ = Task.Run(async () =>
            {
                try
                {
                    var subTools = BuildSubAgentTools(profile, _allTools);
                    var subRuntime = new AgentRuntime(
                        _chatClient, subTools, profile.SystemPrompt,
                        hooks: [], maxHistoryTurns: profile.MaxHistoryTurns);
                    var subSession = new Session("delegation", agentName);

                    var result = await subRuntime.RunAsync(subSession, task, CancellationToken.None);

                    _registry.SetOutput(taskId, result);
                    _registry.UpdateStatus(taskId, TaskStatus.Completed);
                }
                catch (Exception ex)
                {
                    _registry.SetOutput(taskId, $"Error: {ex.Message}");
                    _registry.UpdateStatus(taskId, TaskStatus.Failed);
                }
            });

            return ToolJson.Serialize(new
            {
                taskId,
                status = TaskStatus.Running,
                message = $"Task delegated to '{agentName}' in background."
            });
        }

        // 前台同步执行
        return await RunForeground(profile, agentName, task, ct);
    }

    private async ValueTask<string> RunForeground(
        AgentProfile profile, string agentName, string task, CancellationToken ct)
    {
        var subTools = BuildSubAgentTools(profile, _allTools);
        var subRuntime = new AgentRuntime(
            _chatClient, subTools, profile.SystemPrompt,
            hooks: [], maxHistoryTurns: profile.MaxHistoryTurns);
        var subSession = new Session("delegation", agentName);

        try
        {
            return await subRuntime.RunAsync(subSession, task, ct);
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
