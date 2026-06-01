namespace Yubo.AI.Claw;

public sealed class SkillSelector
{
    /// <summary>
    /// 三级 Skill 选择：always → body，tags/triggers 命中 → body，其余 → 仅索引。
    /// PreferFullSkillSet=true 时全部加载 body（向后兼容）。
    /// </summary>
    public SkillSelectionResult Select(
        TurnContextRequest request,
        IReadOnlyList<SkillDefinition> availableSkills)
    {
        if (availableSkills.Count == 0)
            return new SkillSelectionResult { AllSkills = [], BodySkills = [] };

        // 向后兼容：PreferFullSkillSet 时全加载 body
        if (request.PreferFullSkillSet)
        {
            return new SkillSelectionResult
            {
                AllSkills = availableSkills,
                BodySkills = availableSkills
            };
        }

        var normalizedMessage = request.Message.ToLowerInvariant();
        var goalDesc = (request.GoalDescription ?? "").ToLowerInvariant();

        var bodySkills = new List<SkillDefinition>();

        foreach (var skill in availableSkills)
        {
            // Level 1: always=true → 必选 body
            if (skill.Metadata.Always)
            {
                bodySkills.Add(skill);
                continue;
            }

            // Level 1: 消息包含 skill name
            if (normalizedMessage.Contains(skill.Name.ToLowerInvariant(), StringComparison.Ordinal))
            {
                bodySkills.Add(skill);
                continue;
            }

            // Level 1: 消息匹配 trigger 关键词
            if (MatchesAny(skill.Triggers, normalizedMessage))
            {
                bodySkills.Add(skill);
                continue;
            }

            // Level 1: Goal 描述匹配 tags
            if (!string.IsNullOrEmpty(goalDesc) && MatchesAny(skill.Tags, goalDesc))
            {
                bodySkills.Add(skill);
                continue;
            }

            // Level 0: 仅出现在索引中，不加载 body
        }

        // 降级：没有任何 body 命中时，也保持只出索引（不再全加载）
        // 这是核心变化——原来降级是全加载，现在不降级

        return new SkillSelectionResult
        {
            AllSkills = availableSkills,
            BodySkills = bodySkills
        };
    }

    /// <summary>旧接口兼容：返回 body skills 列表。</summary>
    public IReadOnlyList<SkillDefinition> SelectSkills(
        TurnContextRequest request,
        IReadOnlyList<SkillDefinition> availableSkills)
    {
        return Select(request, availableSkills).BodySkills;
    }

    private static bool MatchesAny(string[] keywords, string text)
    {
        foreach (var keyword in keywords)
        {
            if (keyword is not null && text.Contains(keyword.ToLowerInvariant(), StringComparison.Ordinal))
                return true;
        }
        return false;
    }
}
