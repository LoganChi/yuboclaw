namespace Yubo.AI.Claw;

public sealed class SkillSelector
{
    public IReadOnlyList<SkillDefinition> SelectSkills(
        TurnContextRequest request,
        IReadOnlyList<SkillDefinition> availableSkills)
    {
        if (availableSkills.Count == 0)
            return [];

        if (request.PreferFullSkillSet)
            return availableSkills.ToList();

        var selected = new List<SkillDefinition>();
        var normalizedMessage = request.Message.ToLowerInvariant();

        foreach (var skill in availableSkills)
        {
            if (skill.Metadata.Always)
            {
                selected.Add(skill);
                continue;
            }

            if (normalizedMessage.Contains(skill.Name.ToLowerInvariant(), StringComparison.Ordinal))
            {
                selected.Add(skill);
            }
        }

        return selected.Count > 0 ? selected : availableSkills.ToList();
    }
}
