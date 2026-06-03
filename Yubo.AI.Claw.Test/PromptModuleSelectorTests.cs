namespace Yubo.AI.Claw.Tests;

public class PromptModuleSelectorTests
{
    [Fact]
    public void Select_IncludesReportModules_ForResearchWorkflow()
    {
        var selector = new PromptModuleSelector();

        var result = selector.Select(
            new TurnContextRequest
            {
                Message = "帮我搜索资料并整理成报告"
            },
            [
                Module("report-flow"),
                Module("data-sources"),
                Module("image-gen")
            ],
            [],
            [
                Tool("web_search"),
                Tool("web_fetch")
            ],
            []);

        Assert.Contains(result.PromptModules, module => module.Name == "report-flow");
        Assert.Contains(result.PromptModules, module => module.Name == "data-sources");
        Assert.DoesNotContain(result.PromptModules, module => module.Name == "image-gen");
    }

    [Fact]
    public void Select_IncludesImageModules_WhenImageWorkflowToolsAreSelected()
    {
        var selector = new PromptModuleSelector();

        var result = selector.Select(
            new TurnContextRequest
            {
                Message = "给文档配图并插入图片"
            },
            [
                Module("image-gen"),
                Module("insert-media")
            ],
            [],
            [
                Tool("image_gen"),
                Tool("feishu_cli")
            ],
            []);

        Assert.Equal(
            ["image-gen", "insert-media"],
            result.PromptModules.Select(module => module.Name).OrderBy(x => x));
    }

    [Fact]
    public void Select_LeavesModulesExcluded_WhenSignalsAreWeak()
    {
        var selector = new PromptModuleSelector();

        var result = selector.Select(
            new TurnContextRequest
            {
                Message = "你好"
            },
            [
                Module("report-flow"),
                Module("data-sources"),
                Module("image-gen")
            ],
            [],
            [],
            []);

        Assert.Empty(result.PromptModules);
        Assert.Contains(result.Decisions, decision => decision.Target == "report-flow" && decision.Action == "exclude");
    }

    private static PromptModuleDefinition Module(string name)
    {
        return new PromptModuleDefinition
        {
            Name = name,
            Content = $"module:{name}",
            SourcePath = $"/prompts/{name}.md"
        };
    }

    private static ITool Tool(string name) => new StubTool(name);

    private sealed class StubTool(string name) : ITool
    {
        public string Name => name;
        public string Description => $"{name} stub tool";
        public string ParameterSchema => """{"type":"object","properties":{}}""";

        public ValueTask<string> ExecuteAsync(string argumentsJson, CancellationToken ct)
            => new($"Stub {name} executed");
    }
}
