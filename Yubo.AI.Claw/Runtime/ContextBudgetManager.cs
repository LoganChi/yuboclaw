namespace Yubo.AI.Claw;

public sealed class ContextBudgetManager
{
    public ContextBudgetReport CreateReport(
        string? basePrompt,
        IReadOnlyList<PromptModuleDefinition> promptModules,
        IReadOnlyList<SkillDefinition> skills,
        IReadOnlyList<ITool> tools)
    {
        var basePromptTokens = EstimateTokens(basePrompt);
        var promptModuleTokens = promptModules.Sum(m => EstimateTokens(m.Content));
        var skillIndexTokens = skills.Sum(s => EstimateTokens($"{s.Name}\n{s.Description}"));
        var skillBodyTokens = skills.Sum(s => EstimateTokens(s.Instructions));
        var toolSchemaTokens = tools.Sum(t => EstimateTokens(t.Description + t.ParameterSchema));

        return new ContextBudgetReport
        {
            BasePromptTokens = basePromptTokens,
            PromptModuleTokens = promptModuleTokens,
            SkillIndexTokens = skillIndexTokens,
            SkillBodyTokens = skillBodyTokens,
            ToolSchemaTokens = toolSchemaTokens,
            TotalTokens = basePromptTokens + promptModuleTokens + skillIndexTokens + skillBodyTokens + toolSchemaTokens
        };
    }

    private static int EstimateTokens(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return 0;

        return Math.Max(1, text.Length / 4);
    }
}
