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
    public string? WorkingDirectory { get; init; }
    public IReadOnlyList<string> RecentUserMessages { get; init; } = [];
    public IReadOnlyList<string> RecentActivatedSkills { get; init; } = [];
    public IReadOnlyList<string> RecentActivatedTools { get; init; } = [];
    public IReadOnlyList<string> RecentActivatedMcpCapabilities { get; init; } = [];
    public IReadOnlyList<string> EnabledSkillNames { get; init; } = [];
    public ToolExposure MaxToolExposure { get; init; } = ToolExposure.OnDemand;
    public bool PreferFullSkillSet { get; init; } = false;

    public static TurnContextRequest FromSession(
        Session session,
        string message,
        Goal? goal = null,
        ToolExposure maxToolExposure = ToolExposure.OnDemand,
        bool preferFullSkillSet = false)
    {
        var recentUserMessages = session.GetUserMessages()
            .TakeLast(3)
            .Select(turn => turn.Content)
            .Where(content => !string.IsNullOrWhiteSpace(content))
            .ToList();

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
            WorkingDirectory = ExtractWorkingDirectoryHint(session.SessionPromptNote),
            RecentUserMessages = recentUserMessages,
            RecentActivatedSkills = session.RecentActivatedSkills,
            RecentActivatedTools = session.RecentActivatedTools,
            RecentActivatedMcpCapabilities = session.RecentActivatedMcpCapabilities,
            MaxToolExposure = maxToolExposure,
            PreferFullSkillSet = preferFullSkillSet
        };
    }

    public TurnContextRequest WithEnabledSkills(IReadOnlyList<string> enabledSkillNames)
    {
        return new TurnContextRequest
        {
            Message = Message,
            SessionId = SessionId,
            ChannelId = ChannelId,
            SenderId = SenderId,
            GoalState = GoalState,
            GoalDescription = GoalDescription,
            ProfileId = ProfileId,
            SessionPromptNote = SessionPromptNote,
            WorkingDirectory = WorkingDirectory,
            RecentUserMessages = RecentUserMessages,
            RecentActivatedSkills = RecentActivatedSkills,
            RecentActivatedTools = RecentActivatedTools,
            RecentActivatedMcpCapabilities = RecentActivatedMcpCapabilities,
            EnabledSkillNames = enabledSkillNames,
            MaxToolExposure = MaxToolExposure,
            PreferFullSkillSet = PreferFullSkillSet
        };
    }

    private static string? ExtractWorkingDirectoryHint(string? sessionPromptNote)
    {
        if (string.IsNullOrWhiteSpace(sessionPromptNote))
            return null;

        var lines = sessionPromptNote.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var line in lines)
        {
            if (line.Contains('/') || line.Contains('\\'))
                return line;
        }

        return null;
    }
}
