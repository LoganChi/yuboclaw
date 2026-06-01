namespace Yubo.AI.Claw;

public sealed class ContextBudgetReport
{
    public int BasePromptTokens { get; init; }
    public int PromptModuleTokens { get; init; }
    public int SkillIndexTokens { get; init; }
    public int SkillBodyTokens { get; init; }
    public int ToolSchemaTokens { get; init; }
    public int TotalTokens { get; init; }
}
