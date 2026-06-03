namespace Yubo.AI.Claw;

public sealed class CapabilityCatalog
{
    private readonly Dictionary<string, CapabilityDescriptor> _descriptors;

    public CapabilityCatalog(IEnumerable<CapabilityDescriptor> descriptors)
    {
        _descriptors = descriptors.ToDictionary(d => d.Id, StringComparer.Ordinal);
    }

    public IReadOnlyList<CapabilityDescriptor> Descriptors => _descriptors.Values.ToList().AsReadOnly();

    public IEnumerable<CapabilityDescriptor> OfKind(CapabilityKind kind)
        => _descriptors.Values.Where(d => d.Kind == kind);

    public bool TryGet(string id, out CapabilityDescriptor? descriptor)
        => _descriptors.TryGetValue(id, out descriptor);

    public static CapabilityCatalog Create(
        IReadOnlyList<SkillDefinition> skills,
        IReadOnlyList<PromptModuleDefinition> promptModules,
        IReadOnlyList<ITool> tools,
        McpToolCatalog? mcpToolCatalog = null)
    {
        var descriptors = new List<CapabilityDescriptor>();

        foreach (var skill in skills)
        {
            descriptors.Add(new CapabilityDescriptor
            {
                Id = $"skill:{skill.Name}",
                Kind = CapabilityKind.Skill,
                Name = skill.Name,
                Description = skill.Description,
                Tags = skill.Tags,
                Triggers = skill.Triggers,
                Visibility = skill.UserInvocable ? CapabilityVisibility.OnDemand : CapabilityVisibility.Hidden,
                Requirements = CapabilityRequirement.FromSkillMetadata(skill.Metadata),
                Source = skill.Location,
                Priority = skill.Priority,
                EstimatedPromptTokens = EstimateTokens(skill.Description)
            });
        }

        foreach (var module in promptModules)
        {
            descriptors.Add(new CapabilityDescriptor
            {
                Id = $"prompt_module:{module.Name}",
                Kind = CapabilityKind.PromptModule,
                Name = module.Name,
                Description = module.Name,
                Visibility = CapabilityVisibility.Direct,
                Source = module.SourcePath,
                EstimatedPromptTokens = EstimateTokens(module.Content)
            });
        }

        foreach (var tool in tools)
        {
            descriptors.Add(new CapabilityDescriptor
            {
                Id = $"tool:{tool.Name}",
                Kind = CapabilityKind.Tool,
                Name = tool.Name,
                Description = tool.Description,
                Visibility = tool.Exposure switch
                {
                    ToolExposure.Direct => CapabilityVisibility.Direct,
                    ToolExposure.OnDemand => CapabilityVisibility.OnDemand,
                    _ => CapabilityVisibility.Hidden
                },
                EstimatedPromptTokens = EstimateTokens(tool.Description + tool.ParameterSchema)
            });

            if (tool is McpNativeTool mcpTool)
            {
                descriptors.AddRange(mcpTool.GetServerDescriptors());
                if (mcpToolCatalog is not null)
                {
                    var mergedToolCatalog = mcpTool.GetCachedToolCatalog().Merge(mcpToolCatalog);
                    descriptors.AddRange(mergedToolCatalog.ToCapabilityDescriptors());
                    mcpToolCatalog = null;
                }
                else
                {
                    descriptors.AddRange(mcpTool.GetCachedToolCatalog().ToCapabilityDescriptors());
                }
            }
        }

        if (mcpToolCatalog is not null)
            descriptors.AddRange(mcpToolCatalog.ToCapabilityDescriptors());

        return new CapabilityCatalog(descriptors);
    }

    private static int EstimateTokens(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return 0;

        return Math.Max(1, text.Length / 4);
    }
}
