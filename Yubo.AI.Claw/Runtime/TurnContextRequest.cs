namespace Yubo.AI.Claw;

public sealed class TurnContextRequest
{
    public string Message { get; init; } = "";
    public string? SessionId { get; init; }
    public string? ChannelId { get; init; }
    public string? SenderId { get; init; }
    public GoalState? GoalState { get; init; }
    public string? GoalDescription { get; init; }
    public string? ProfileId { get; init; }
    public string? SessionPromptNote { get; init; }
    public ToolExposure MaxToolExposure { get; init; } = ToolExposure.OnDemand;
    public bool PreferFullSkillSet { get; init; } = true;

    public static TurnContextRequest FromSession(
        Session session,
        string message,
        Goal? goal = null,
        ToolExposure maxToolExposure = ToolExposure.OnDemand,
        bool preferFullSkillSet = true)
    {
        return new TurnContextRequest
        {
            Message = message,
            SessionId = session.Id,
            ChannelId = session.ChannelId,
            SenderId = session.SenderId,
            GoalState = goal?.State,
            GoalDescription = goal?.Description,
            ProfileId = session.PromptProfileId,
            SessionPromptNote = session.SessionPromptNote,
            MaxToolExposure = maxToolExposure,
            PreferFullSkillSet = preferFullSkillSet
        };
    }
}
