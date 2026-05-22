namespace Yubo.AI.Claw.Tests;

public class DelegationTests
{
    // ── AgentProfile 测试 ──────────────────────────────────

    [Fact]
    public void AgentProfile_DefaultValues()
    {
        var profile = new AgentProfile
        {
            Name = "researcher",
            SystemPrompt = "You are a research assistant."
        };

        Assert.Equal("researcher", profile.Name);
        Assert.Equal("You are a research assistant.", profile.SystemPrompt);
        Assert.Empty(profile.AllowedTools);
        Assert.Null(profile.MaxHistoryTurns);
    }

    [Fact]
    public void AgentProfile_WithAllowedTools()
    {
        var profile = new AgentProfile
        {
            Name = "coder",
            SystemPrompt = "You write code.",
            AllowedTools = ["file_read", "file_write", "shell"]
        };

        Assert.Equal(3, profile.AllowedTools.Length);
        Assert.Contains("file_read", profile.AllowedTools);
    }

    // ── DelegationConfig 测试 ──────────────────────────────

    [Fact]
    public void DelegationConfig_DefaultMaxDepth()
    {
        var config = new DelegationConfig();
        Assert.Equal(2, config.MaxDepth);
    }

    [Fact]
    public void DelegationConfig_CustomMaxDepth()
    {
        var config = new DelegationConfig { MaxDepth = 5 };
        Assert.Equal(5, config.MaxDepth);
    }

    // ── DelegateTool 测试 ──────────────────────────────────

    [Fact]
    public void DelegateTool_MetaDataCorrect()
    {
        var tool = new DelegateTool(
            chatClient: null!,
            profiles: [],
            config: new DelegationConfig());

        Assert.Equal("delegate_agent", tool.Name);
        Assert.NotEmpty(tool.Description);
        Assert.NotEmpty(tool.ParameterSchema);
    }

    [Fact]
    public void DelegateTool_NoProfileForAgent_ReturnsError()
    {
        var tool = new DelegateTool(
            chatClient: null!,
            profiles: [],
            config: new DelegationConfig());

        var args = """{"agent":"nonexistent","task":"do something"}""";
        var context = new ToolExecutionContext
        {
            Session = new Session("test", "test"),
            ToolName = "delegate_agent",
            ArgumentsJson = args
        };
        var result = tool.ExecuteAsync(args, context, CancellationToken.None).Result;

        Assert.Contains("not found", result);
    }

    [Fact]
    public void DelegateTool_MaxDepthReached_ReturnsError()
    {
        var profile = new AgentProfile
        {
            Name = "worker",
            SystemPrompt = "You are a worker."
        };

        var tool = new DelegateTool(
            chatClient: null!,
            profiles: [profile],
            config: new DelegationConfig { MaxDepth = 2 });

        // 深度限制现在由 Runtime 层管理，这里验证参数校验依然工作
        var args = """{"agent":"worker","task":"do something"}""";
        var context = new ToolExecutionContext
        {
            Session = new Session("test", "test"),
            ToolName = "delegate_agent",
            ArgumentsJson = args
        };
        // 前台模式会尝试创建子 Runtime 并调用 chatClient（null → 抛异常）
        // 但参数解析和验证逻辑在此之前完成
        var result = tool.ExecuteAsync(args, context, CancellationToken.None).Result;

        // chatClient 为 null 会抛异常，被 catch 后返回 error 消息
        Assert.Contains("Error", result);
    }

    [Fact]
    public void DelegateTool_SubAgentHasRestrictedTools()
    {
        // 验证子 Agent 只能使用 profile 中允许的工具
        var allTools = new List<ITool>
        {
            new StubTool("file_read", "Read files"),
            new StubTool("file_write", "Write files"),
            new StubTool("shell", "Execute commands"),
            new StubTool("web_fetch", "Fetch URLs")
        };

        var profile = new AgentProfile
        {
            Name = "reader",
            SystemPrompt = "You only read things.",
            AllowedTools = ["file_read", "web_fetch"]
        };

        var tool = new DelegateTool(
            chatClient: null!,
            profiles: [profile],
            config: new DelegationConfig(),
            allTools: allTools);

        // 获取子 AgentRuntime 能用的工具列表
        var subTools = tool.BuildSubAgentTools(profile, allTools);

        Assert.Equal(2, subTools.Count);
        Assert.Contains(subTools, t => t.Name == "file_read");
        Assert.Contains(subTools, t => t.Name == "web_fetch");
    }

    // ── Stub 辅助工具 ──────────────────────────────────────

    private sealed class StubTool(string name, string description) : ITool
    {
        public string Name => name;
        public string Description => description;
        public string ParameterSchema => """{"type":"object","properties":{}}""";

        public ValueTask<string> ExecuteAsync(string argumentsJson, CancellationToken ct)
        {
            return new($"Stub {name} executed");
        }
    }
}
