namespace Yubo.AI.Claw;

public sealed class ContextBudgetManager
{
    /// <summary>
    /// 旧接口（向后兼容）：所有 skill 同时作为 index 和 body 计算。
    /// </summary>
    public ContextBudgetReport CreateReport(
        string? basePrompt,
        IReadOnlyList<PromptModuleDefinition> promptModules,
        IReadOnlyList<SkillDefinition> skills,
        IReadOnlyList<ITool> tools)
    {
        return CreateReport(basePrompt, promptModules, skills, skills, tools);
    }

    /// <summary>
    /// 新接口：区分 indexSkills（Level 0 索引）和 bodySkills（Level 1 正文）。
    /// </summary>
    public ContextBudgetReport CreateReport(
        string? basePrompt,
        IReadOnlyList<PromptModuleDefinition> promptModules,
        IReadOnlyList<SkillDefinition> indexSkills,
        IReadOnlyList<SkillDefinition> bodySkills,
        IReadOnlyList<ITool> tools)
    {
        var basePromptTokens = EstimateTokens(basePrompt);
        var promptModuleTokens = promptModules.Sum(m => EstimateTokens(m.Content));
        var skillIndexTokens = indexSkills.Sum(s => EstimateTokens($"{s.Name}\n{s.Description}"));
        var skillBodyTokens = bodySkills.Sum(s => EstimateTokens(s.Instructions));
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
