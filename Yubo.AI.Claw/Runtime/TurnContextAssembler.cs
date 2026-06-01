namespace Yubo.AI.Claw;

public sealed class TurnContextAssembler
{
    private readonly SkillSelector _skillSelector;
    private readonly ToolSelector _toolSelector;
    private readonly McpSelector _mcpSelector;
    private readonly ContextBudgetManager _budgetManager;

    public TurnContextAssembler(
        SkillSelector skillSelector,
        ToolSelector toolSelector,
        McpSelector mcpSelector,
        ContextBudgetManager budgetManager)
    {
        _skillSelector = skillSelector;
        _toolSelector = toolSelector;
        _mcpSelector = mcpSelector;
        _budgetManager = budgetManager;
    }

    public TurnContextPlan BuildPlan(
        TurnContextRequest request,
        CapabilityCatalog catalog,
        string? basePrompt,
        IReadOnlyList<PromptModuleDefinition> promptModules,
        IReadOnlyList<SkillDefinition> skills,
        IReadOnlyList<ITool> tools,
        PromptProfile? profile = null)
    {
        var effectiveBasePrompt = BuildEffectiveBasePrompt(basePrompt, request, profile);
        var scopedPromptModules = ApplyPromptModuleProfile(promptModules, profile);
        var scopedSkills = ApplySkillProfile(skills, profile);

        var skillSelection = _skillSelector.Select(request, scopedSkills);
        var visibleTools = _toolSelector.SelectTools(request, tools, profile?.ToolExposureOverrides);
        var selectedMcpCapabilities = _mcpSelector.SelectCapabilities(request, catalog);

        var systemPrompt = SkillPromptBuilder.BuildPrompt(
            effectiveBasePrompt,
            scopedPromptModules.Select(m => m.Content).ToList(),
            skillSelection.AllSkills,
            skillSelection.BodySkills);

        var activatedCapabilities = catalog.Descriptors
            .Where(d =>
                skillSelection.BodySkills.Any(s => d.Id == $"skill:{s.Name}") ||
                scopedPromptModules.Any(m => d.Id == $"prompt_module:{m.Name}") ||
                visibleTools.Any(t => d.Id == $"tool:{t.Name}") ||
                selectedMcpCapabilities.Any(m => m.Id == d.Id))
            .ToList();

        var budgetReport = _budgetManager.CreateReport(effectiveBasePrompt, scopedPromptModules, skillSelection.AllSkills, skillSelection.BodySkills, visibleTools);

        return new TurnContextPlan
        {
            Request = request,
            Catalog = catalog,
            PromptModules = scopedPromptModules,
            Skills = skillSelection.BodySkills,
            VisibleTools = visibleTools,
            ActivatedCapabilities = activatedCapabilities,
            SystemPrompt = systemPrompt,
            BudgetReport = budgetReport,
            AppliedProfileId = profile?.Id ?? request.ProfileId ?? ""
        };
    }

    private static string? BuildEffectiveBasePrompt(string? basePrompt, TurnContextRequest request, PromptProfile? profile)
    {
        var segments = new List<string>();
        if (!string.IsNullOrWhiteSpace(profile?.BasePromptOverride))
            segments.Add(profile.BasePromptOverride!);
        else if (!string.IsNullOrWhiteSpace(basePrompt))
            segments.Add(basePrompt!);

        if (!string.IsNullOrWhiteSpace(request.SessionPromptNote))
        {
            segments.Add("# Session Prompt Note");
            segments.Add(request.SessionPromptNote!);
        }

        return segments.Count == 0 ? null : string.Join("\n\n", segments);
    }

    private static IReadOnlyList<PromptModuleDefinition> ApplyPromptModuleProfile(
        IReadOnlyList<PromptModuleDefinition> promptModules,
        PromptProfile? profile)
    {
        IEnumerable<PromptModuleDefinition> query = promptModules;

        if (profile is not null && profile.EnabledPromptModules.Count > 0)
        {
            var enabled = new HashSet<string>(profile.EnabledPromptModules, StringComparer.Ordinal);
            query = query.Where(m => enabled.Contains(m.Name));
        }

        if (profile is not null && profile.DisabledPromptModules.Count > 0)
        {
            var disabled = new HashSet<string>(profile.DisabledPromptModules, StringComparer.Ordinal);
            query = query.Where(m => !disabled.Contains(m.Name));
        }

        var ordered = query.ToList();
        if (profile is null || profile.ModuleOrder.Count == 0)
            return ordered;

        var orderMap = profile.ModuleOrder
            .Select((name, index) => new { name, index })
            .ToDictionary(x => x.name, x => x.index, StringComparer.Ordinal);

        return ordered
            .OrderBy(m => orderMap.TryGetValue(m.Name, out var index) ? index : int.MaxValue)
            .ThenBy(m => m.Name, StringComparer.Ordinal)
            .ToList();
    }

    private static IReadOnlyList<SkillDefinition> ApplySkillProfile(
        IReadOnlyList<SkillDefinition> skills,
        PromptProfile? profile)
    {
        IEnumerable<SkillDefinition> query = skills;

        if (profile is not null && profile.EnabledSkills.Count > 0)
        {
            var enabled = new HashSet<string>(profile.EnabledSkills, StringComparer.Ordinal);
            query = query.Where(s => enabled.Contains(s.Name));
        }

        if (profile is not null && profile.DisabledSkills.Count > 0)
        {
            var disabled = new HashSet<string>(profile.DisabledSkills, StringComparer.Ordinal);
            query = query.Where(s => !disabled.Contains(s.Name));
        }

        return query.ToList();
    }
}
