namespace Yubo.AI.Claw;

public sealed class TurnExecutionBundle
{
    public required AgentRuntime Runtime { get; init; }
    public required TurnEngine TurnEngine { get; init; }
    public required TurnContextPlan Plan { get; init; }
    public required IReadOnlyList<IToolHook> Hooks { get; init; }
}
