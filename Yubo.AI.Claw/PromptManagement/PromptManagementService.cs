using System.Text.Json;

namespace Yubo.AI.Claw;

public sealed class PromptManagementService
{
    private const string DefaultProfileId = "default";
    private const string ProfileKeyPrefix = "prompt_profile:";

    private readonly IMemoryStore _store;
    private readonly Func<string> _basePromptProvider;
    private readonly Func<IReadOnlyList<PromptModuleDefinition>> _promptModuleProvider;
    private readonly Func<IReadOnlyList<SkillDefinition>> _skillProvider;
    private readonly Func<IReadOnlyList<ITool>> _toolProvider;
    private readonly Func<CapabilityCatalog> _catalogProvider;
    private readonly TurnContextAssembler _assembler;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = null,
        WriteIndented = false
    };

    public PromptManagementService(
        IMemoryStore store,
        Func<string> basePromptProvider,
        Func<IReadOnlyList<PromptModuleDefinition>> promptModuleProvider,
        Func<IReadOnlyList<SkillDefinition>> skillProvider,
        Func<IReadOnlyList<ITool>> toolProvider,
        Func<CapabilityCatalog> catalogProvider,
        TurnContextAssembler assembler)
    {
        _store = store;
        _basePromptProvider = basePromptProvider;
        _promptModuleProvider = promptModuleProvider;
        _skillProvider = skillProvider;
        _toolProvider = toolProvider;
        _catalogProvider = catalogProvider;
        _assembler = assembler;
    }

    public async ValueTask<IReadOnlyList<PromptProfile>> ListProfilesAsync(CancellationToken ct)
    {
        await EnsureDefaultProfileAsync(ct);

        var keys = await _store.ListNotesWithPrefixAsync(ProfileKeyPrefix, ct);
        var profiles = new List<PromptProfile>();
        foreach (var key in keys)
        {
            var profile = await LoadProfileByKeyAsync(key, ct);
            if (profile is not null)
                profiles.Add(profile);
        }

        return profiles
            .OrderByDescending(p => p.Id == DefaultProfileId)
            .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async ValueTask<PromptProfile?> TryGetProfileAsync(string id, CancellationToken ct)
    {
        await EnsureDefaultProfileAsync(ct);
        if (string.IsNullOrWhiteSpace(id))
            return null;

        return await LoadProfileByKeyAsync(ProfileKey(id.Trim()), ct);
    }

    public async ValueTask<PromptProfile> GetEffectiveProfileAsync(string? id, CancellationToken ct)
    {
        var @default = await EnsureDefaultProfileAsync(ct);
        if (string.IsNullOrWhiteSpace(id))
            return @default;

        var profile = await LoadProfileByKeyAsync(ProfileKey(id.Trim()), ct);
        return profile ?? @default;
    }

    public async ValueTask<PromptProfile> SaveProfileAsync(PromptProfile profile, CancellationToken ct)
    {
        var normalized = NormalizeProfile(profile);
        var json = JsonSerializer.Serialize(normalized, JsonOptions);
        await _store.SaveNoteAsync(ProfileKey(normalized.Id), json, ct);
        return normalized;
    }

    public async ValueTask<bool> DeleteProfileAsync(string id, CancellationToken ct)
    {
        if (string.Equals(id, DefaultProfileId, StringComparison.Ordinal))
            return false;

        var key = ProfileKey(id);
        var existing = await _store.LoadNoteAsync(key, ct);
        if (existing is null)
            return false;

        await _store.DeleteNoteAsync(key, ct);
        return true;
    }

    public PromptCatalogSnapshot GetCatalogSnapshot()
    {
        var catalog = _catalogProvider();
        return new PromptCatalogSnapshot
        {
            BasePrompt = _basePromptProvider(),
            PromptModules = _promptModuleProvider(),
            Skills = _skillProvider(),
            Tools = catalog.OfKind(CapabilityKind.Tool).ToList(),
            McpCapabilities = catalog.Descriptors
                .Where(d => d.Kind is CapabilityKind.McpServer or CapabilityKind.McpTool)
                .ToList()
        };
    }

    public async ValueTask<PromptAssemblyPreview> BuildPreviewAsync(
        string profileId,
        string? message,
        string? sessionPromptNote,
        CancellationToken ct)
    {
        var profile = await GetEffectiveProfileAsync(profileId, ct);
        var request = new TurnContextRequest
        {
            Message = message ?? "",
            ProfileId = profile.Id,
            SessionPromptNote = sessionPromptNote,
            PreferFullSkillSet = true
        };

        var plan = _assembler.BuildPlan(
            request,
            _catalogProvider(),
            _basePromptProvider(),
            _promptModuleProvider(),
            _skillProvider(),
            _toolProvider(),
            profile);

        return new PromptAssemblyPreview
        {
            ProfileId = profile.Id,
            ProfileName = profile.Name,
            FinalSystemPrompt = plan.SystemPrompt,
            ActiveModules = plan.PromptModules.Select(m => m.Name).ToList(),
            ActiveSkills = plan.Skills.Select(s => s.Name).ToList(),
            ActiveTools = plan.VisibleTools.Select(t => t.Name).ToList(),
            BudgetReport = plan.BudgetReport
        };
    }

    public async ValueTask<PromptProfile> EnsureDefaultProfileAsync(CancellationToken ct)
    {
        var key = ProfileKey(DefaultProfileId);
        var existing = await LoadProfileByKeyAsync(key, ct);
        if (existing is not null)
            return existing;

        var created = CreateDefaultProfile();
        await SaveProfileAsync(created, ct);
        return created;
    }

    private async ValueTask<PromptProfile?> LoadProfileByKeyAsync(string key, CancellationToken ct)
    {
        var json = await _store.LoadNoteAsync(key, ct);
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            var profile = JsonSerializer.Deserialize<PromptProfile>(json, JsonOptions);
            return profile is null ? null : NormalizeProfile(profile);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static PromptProfile NormalizeProfile(PromptProfile profile)
    {
        var normalizedId = string.IsNullOrWhiteSpace(profile.Id) ? DefaultProfileId : profile.Id.Trim();
        var normalizedName = string.IsNullOrWhiteSpace(profile.Name) ? normalizedId : profile.Name.Trim();

        return new PromptProfile
        {
            Id = normalizedId,
            Name = normalizedName,
            Description = profile.Description?.Trim() ?? "",
            BasePromptOverride = string.IsNullOrWhiteSpace(profile.BasePromptOverride)
                ? null
                : profile.BasePromptOverride.Trim(),
            EnabledPromptModules = Distinct(profile.EnabledPromptModules),
            DisabledPromptModules = Distinct(profile.DisabledPromptModules),
            EnabledSkills = Distinct(profile.EnabledSkills),
            DisabledSkills = Distinct(profile.DisabledSkills),
            ToolExposureOverrides = NormalizeExposureOverrides(profile.ToolExposureOverrides),
            McpServerOverrides = new Dictionary<string, bool>(profile.McpServerOverrides, StringComparer.Ordinal),
            ModuleOrder = Distinct(profile.ModuleOrder),
            Notes = profile.Notes?.Trim() ?? "",
            UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };
    }

    private static Dictionary<string, string> NormalizeExposureOverrides(Dictionary<string, string> overrides)
    {
        var normalized = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in overrides)
        {
            if (string.IsNullOrWhiteSpace(pair.Key) || string.IsNullOrWhiteSpace(pair.Value))
                continue;

            var value = pair.Value.Trim().ToLowerInvariant();
            if (value is "direct" or "ondemand" or "hidden")
                normalized[pair.Key.Trim()] = value;
        }

        return normalized;
    }

    private static List<string> Distinct(IEnumerable<string> values)
    {
        return values
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Select(v => v.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    private static PromptProfile CreateDefaultProfile()
    {
        return new PromptProfile
        {
            Id = DefaultProfileId,
            Name = "默认配置",
            Description = "使用当前项目默认的提示词、模块、技能与工具暴露策略。",
            UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };
    }

    private static string ProfileKey(string id) => $"{ProfileKeyPrefix}{id}";
}
