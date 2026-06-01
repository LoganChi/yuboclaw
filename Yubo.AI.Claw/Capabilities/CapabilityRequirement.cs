namespace Yubo.AI.Claw;

public sealed class CapabilityRequirement
{
    public string[] Os { get; init; } = [];
    public string[] RequireEnv { get; init; } = [];
    public string[] RequireBins { get; init; } = [];

    public static CapabilityRequirement FromSkillMetadata(SkillMetadata metadata)
    {
        return new CapabilityRequirement
        {
            Os = metadata.Os,
            RequireEnv = metadata.RequireEnv,
            RequireBins = metadata.RequireBins
        };
    }
}
