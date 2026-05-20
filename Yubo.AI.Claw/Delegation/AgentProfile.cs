namespace Yubo.AI.Claw;

/// <summary>
/// 子 Agent 配置：定义名称、system prompt、允许的工具列表。
/// </summary>
public sealed class AgentProfile
{
    public required string Name { get; init; }
    public required string SystemPrompt { get; init; }
    public string[] AllowedTools { get; init; } = [];
    public int? MaxHistoryTurns { get; init; }
}
