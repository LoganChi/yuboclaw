namespace Yubo.AI.Claw;

public sealed class SkillSelector
{
    private const int ScoreThreshold = 5;

    public SkillSelectionResult Select(
        TurnContextRequest request,
        IReadOnlyList<SkillDefinition> availableSkills)
    {
        if (availableSkills.Count == 0)
            return new SkillSelectionResult { AllSkills = [], BodySkills = [], Decisions = [] };

        var decisions = new List<TurnContextDecision>();

        if (request.PreferFullSkillSet)
        {
            decisions.AddRange(availableSkills.Select(skill => new TurnContextDecision
            {
                Category = "skill",
                Target = skill.Name,
                Action = "expand",
                Reason = "PreferFullSkillSet=true"
            }));

            return new SkillSelectionResult
            {
                AllSkills = availableSkills,
                BodySkills = availableSkills,
                Decisions = decisions
            };
        }

        var currentMessage = request.Message.ToLowerInvariant();
        var goalDescription = (request.GoalDescription ?? "").ToLowerInvariant();
        var sessionNote = (request.SessionPromptNote ?? "").ToLowerInvariant();
        var workingDirectory = (request.WorkingDirectory ?? "").ToLowerInvariant();
        var recentMessages = request.RecentUserMessages
            .Select(message => message.ToLowerInvariant())
            .ToList();
        var recentActivatedSkills = new HashSet<string>(request.RecentActivatedSkills, StringComparer.OrdinalIgnoreCase);
        var enabledSkillNames = new HashSet<string>(request.EnabledSkillNames, StringComparer.OrdinalIgnoreCase);

        var bodySkills = new List<SkillDefinition>();

        foreach (var skill in availableSkills)
        {
            var reasons = new List<string>();
            var score = 0;

            if (skill.Metadata.Always)
            {
                score += 100;
                reasons.Add("skill metadata Always=true");
            }

            if (ContainsText(currentMessage, skill.Name))
            {
                score += 10;
                reasons.Add("user message mentions skill name");
            }

            if (MatchesAny(skill.Triggers, currentMessage))
            {
                score += 8;
                reasons.Add("user message matched skill trigger");
            }

            if (!string.IsNullOrEmpty(goalDescription) && MatchesAny(skill.Tags, goalDescription))
            {
                score += 6;
                reasons.Add("goal description matched skill tag");
            }

            if (!string.IsNullOrEmpty(goalDescription) && MatchesText(goalDescription, skill.Description))
            {
                score += 4;
                reasons.Add("goal description matched skill description");
            }

            if (enabledSkillNames.Contains(skill.Name))
            {
                score += 3;
                reasons.Add("prompt profile explicitly enabled this skill");
            }

            if (recentActivatedSkills.Contains(skill.Name))
            {
                score += 4;
                reasons.Add("skill was recently activated in this session");
            }

            if (recentMessages.Any(message => ContainsText(message, skill.Name) || MatchesAny(skill.Triggers, message)))
            {
                score += 5;
                reasons.Add("recent user context referenced this skill");
            }

            if (!string.IsNullOrEmpty(sessionNote) && MatchesAny(skill.Tags, sessionNote))
            {
                score += 2;
                reasons.Add("session prompt note matched skill tag");
            }

            if (!string.IsNullOrEmpty(workingDirectory) && ContainsText(workingDirectory, Path.GetFileName(skill.Location)))
            {
                score += 2;
                reasons.Add("working directory hint matched skill location");
            }

            if (!string.IsNullOrEmpty(workingDirectory) && skill.Location.Contains(workingDirectory, StringComparison.OrdinalIgnoreCase))
            {
                score += 2;
                reasons.Add("skill location aligned with working directory hint");
            }

            if (score >= ScoreThreshold)
            {
                bodySkills.Add(skill);
                decisions.Add(CreateSkillDecision(skill.Name, "expand", string.Join("; ", reasons)));
            }
            else
            {
                decisions.Add(CreateSkillDecision(
                    skill.Name,
                    "index_only",
                    reasons.Count == 0
                        ? "no strong signal from message, goal, recent context, profile, or location"
                        : $"signals too weak for expansion (score={score}): {string.Join("; ", reasons)}"));
            }
        }

        return new SkillSelectionResult
        {
            AllSkills = availableSkills,
            BodySkills = bodySkills,
            Decisions = decisions
        };
    }

    public IReadOnlyList<SkillDefinition> SelectSkills(
        TurnContextRequest request,
        IReadOnlyList<SkillDefinition> availableSkills)
    {
        return Select(request, availableSkills).BodySkills;
    }

    private static TurnContextDecision CreateSkillDecision(string skillName, string action, string reason)
    {
        return new TurnContextDecision
        {
            Category = "skill",
            Target = skillName,
            Action = action,
            Reason = reason
        };
    }

    private static bool MatchesAny(IEnumerable<string> keywords, string text)
    {
        foreach (var keyword in keywords)
        {
            if (!string.IsNullOrWhiteSpace(keyword) &&
                text.Contains(keyword.ToLowerInvariant(), StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsText(string source, string candidate)
    {
        return !string.IsNullOrWhiteSpace(candidate)
               && source.Contains(candidate.ToLowerInvariant(), StringComparison.Ordinal);
    }

    private static bool MatchesText(string source, string target)
    {
        if (string.IsNullOrWhiteSpace(target))
            return false;

        var words = target
            .ToLowerInvariant()
            .Split([' ', '\r', '\n', '\t', ',', '.', ':', ';', '-', '_', '/', '\\'], StringSplitOptions.RemoveEmptyEntries)
            .Where(word => word.Length >= 4)
            .Distinct()
            .Take(8);

        return words.Any(source.Contains);
    }
}
