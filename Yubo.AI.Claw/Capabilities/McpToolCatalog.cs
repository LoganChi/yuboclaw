using Microsoft.Extensions.Configuration;
using System.Text.Json;

namespace Yubo.AI.Claw;

public sealed class McpToolCatalog
{
    private readonly Dictionary<string, IReadOnlyList<McpToolDescriptor>> _toolsByServer;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = false
    };

    public McpToolCatalog(IReadOnlyDictionary<string, IReadOnlyList<McpToolDescriptor>> toolsByServer)
    {
        _toolsByServer = toolsByServer.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
    }

    public static McpToolCatalog Empty { get; } = new(new Dictionary<string, IReadOnlyList<McpToolDescriptor>>(StringComparer.OrdinalIgnoreCase));

    public bool IsEmpty => _toolsByServer.Count == 0;

    public IReadOnlyList<McpToolDescriptor> GetTools(string serverName)
    {
        return _toolsByServer.TryGetValue(serverName, out var tools) ? tools : [];
    }

    public string ToJson()
    {
        var serializable = _toolsByServer.ToDictionary(
            pair => pair.Key,
            pair => pair.Value.Select(tool => tool.Normalize()).ToList(),
            StringComparer.OrdinalIgnoreCase);

        return JsonSerializer.Serialize(serializable, JsonOptions);
    }

    public static McpToolCatalog FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return Empty;

        try
        {
            var parsed = JsonSerializer.Deserialize<Dictionary<string, List<McpToolDescriptor>>>(json, JsonOptions);
            if (parsed is null || parsed.Count == 0)
                return Empty;

            var normalized = parsed
                .Where(pair => !string.IsNullOrWhiteSpace(pair.Key))
                .Select(pair => new
                {
                    Server = pair.Key.Trim(),
                    Tools = (IReadOnlyList<McpToolDescriptor>)pair.Value
                        .Where(tool => !string.IsNullOrWhiteSpace(tool.Name))
                        .Select(tool => tool.Normalize())
                        .ToList()
                })
                .Where(pair => pair.Tools.Count > 0)
                .ToDictionary(pair => pair.Server, pair => pair.Tools, StringComparer.OrdinalIgnoreCase);

            return normalized.Count == 0 ? Empty : new McpToolCatalog(normalized);
        }
        catch (JsonException)
        {
            return Empty;
        }
    }

    public IReadOnlyList<CapabilityDescriptor> ToCapabilityDescriptors()
    {
        return _toolsByServer
            .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .SelectMany(pair => pair.Value
                .OrderBy(tool => tool.Name, StringComparer.Ordinal)
                .Select(tool => new CapabilityDescriptor
                {
                    Id = $"mcp_tool:{pair.Key}:{tool.Name}",
                    Kind = CapabilityKind.McpTool,
                    Name = $"{pair.Key}.{tool.Name}",
                    Description = BuildDescription(pair.Key, tool),
                    Tags = tool.Tags.ToArray(),
                    Triggers = tool.Triggers.ToArray(),
                    Visibility = CapabilityVisibility.OnDemand,
                    Source = pair.Key,
                    EstimatedPromptTokens = EstimateTokens(pair.Key, tool)
                }))
            .ToList();
    }

    public McpToolCatalog Merge(McpToolCatalog other)
    {
        var merged = new Dictionary<string, IReadOnlyList<McpToolDescriptor>>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in _toolsByServer)
            merged[pair.Key] = pair.Value;

        foreach (var pair in other._toolsByServer)
        {
            if (!merged.TryGetValue(pair.Key, out var existing))
            {
                merged[pair.Key] = pair.Value;
                continue;
            }

            var combined = existing
                .Concat(pair.Value)
                .GroupBy(tool => tool.Name, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First().Normalize())
                .ToList();

            merged[pair.Key] = combined;
        }

        return new McpToolCatalog(merged);
    }

    public static McpToolCatalog FromConfiguration(IConfiguration configuration)
    {
        var section = configuration.GetSection("McpToolCatalog");
        if (!section.Exists())
            return Empty;

        var normalized = new Dictionary<string, IReadOnlyList<McpToolDescriptor>>(StringComparer.OrdinalIgnoreCase);
        foreach (var serverSection in section.GetChildren())
        {
            if (string.IsNullOrWhiteSpace(serverSection.Key))
                continue;

            var tools = new List<McpToolDescriptor>();
            foreach (var toolSection in serverSection.GetChildren())
            {
                var descriptor = ReadDescriptor(toolSection);
                if (!string.IsNullOrWhiteSpace(descriptor.Name))
                    tools.Add(descriptor.Normalize());
            }

            if (tools.Count > 0)
                normalized[serverSection.Key.Trim()] = tools;
        }

        return normalized.Count == 0 ? Empty : new McpToolCatalog(normalized);
    }

    private static McpToolDescriptor ReadDescriptor(IConfigurationSection toolSection)
    {
        return new McpToolDescriptor
        {
            Name = toolSection["Name"] ?? "",
            Description = toolSection["Description"] ?? "",
            Tags = ReadList(toolSection.GetSection("Tags")),
            Triggers = ReadList(toolSection.GetSection("Triggers")),
            InputHints = ReadList(toolSection.GetSection("InputHints"))
        };
    }

    private static List<string> ReadList(IConfigurationSection section)
    {
        return section.GetChildren()
            .Select(child => child.Value)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Cast<string>()
            .ToList();
    }

    private static string BuildDescription(string serverName, McpToolDescriptor tool)
    {
        var description = string.IsNullOrWhiteSpace(tool.Description)
            ? $"MCP tool '{tool.Name}' from server '{serverName}'."
            : tool.Description.Trim();

        if (tool.InputHints.Count == 0)
            return description;

        return $"{description} Inputs: {string.Join(", ", tool.InputHints)}";
    }

    private static int EstimateTokens(string serverName, McpToolDescriptor tool)
    {
        var json = JsonSerializer.Serialize(tool);
        return Math.Max(1, (serverName.Length + json.Length) / 4);
    }
}

public sealed class McpToolDescriptor
{
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public List<string> Tags { get; init; } = [];
    public List<string> Triggers { get; init; } = [];
    public List<string> InputHints { get; init; } = [];

    public McpToolDescriptor Normalize()
    {
        return new McpToolDescriptor
        {
            Name = Name.Trim(),
            Description = Description?.Trim() ?? "",
            Tags = NormalizeList(Tags),
            Triggers = NormalizeList(Triggers),
            InputHints = NormalizeList(InputHints)
        };
    }

    private static List<string> NormalizeList(IEnumerable<string> values)
    {
        return values
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
