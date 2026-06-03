using System.Collections.Concurrent;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Yubo.AI.Claw;

public sealed class McpServerConfig
{
    public required string Endpoint { get; init; }
    public int TimeoutSeconds { get; init; } = 30;
    public string TransportMode { get; init; } = "AutoDetect";
}

public sealed class McpNativeTool : ITool, IToolActionDescriptorProvider
{
    private readonly Dictionary<string, McpServerConfig> _servers;
    private readonly ConcurrentDictionary<string, McpClient> _clients = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, IReadOnlyList<McpToolDescriptor>> _toolCatalogCache = new(StringComparer.Ordinal);

    public McpNativeTool() : this(new Dictionary<string, McpServerConfig>(StringComparer.Ordinal)) { }

    public McpNativeTool(Dictionary<string, McpServerConfig> servers)
    {
        _servers = new Dictionary<string, McpServerConfig>(servers, StringComparer.Ordinal);
    }

    public string Name => "mcp";
    public ToolExposure Exposure => ToolExposure.OnDemand;

    public string Description =>
        "Bridge to external MCP (Model Context Protocol) servers. " +
        "List and call tools provided by configured MCP servers.";

    public IReadOnlyDictionary<string, McpServerConfig> Servers => _servers;

    public string ParameterSchema => """
        {
            "type": "object",
            "properties": {
                "action": {
                    "type": "string",
                    "enum": ["list_tools", "call_tool"],
                    "description": "The action to perform"
                },
                "server": { "type": "string", "description": "MCP server name" },
                "tool_name": { "type": "string", "description": "Tool name to call (for call_tool)" },
                "arguments": { "type": "object", "description": "Tool call arguments (for call_tool)" }
            },
            "required": ["action", "server"]
        }
        """;

    public ToolActionDescriptor ResolveActionDescriptor(string argumentsJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(argumentsJson);
            var action = doc.RootElement.TryGetProperty("action", out var a) ? a.GetString() ?? "" : "";

            return action switch
            {
                "call_tool" => new() { IsMutation = true, RequiresApproval = true, Summary = "Call MCP tool" },
                _ => new() { IsMutation = false, RequiresApproval = false, Summary = $"MCP {action}" }
            };
        }
        catch
        {
            return new() { IsMutation = false, Summary = "MCP (unknown action)" };
        }
    }

    public async ValueTask<string> ExecuteAsync(string argumentsJson, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
        var root = doc.RootElement;

        if (!root.TryGetProperty("action", out var actionEl) || string.IsNullOrWhiteSpace(actionEl.GetString()))
            return ToolJson.Error("'action' is required.");

        if (!root.TryGetProperty("server", out var serverEl) || string.IsNullOrWhiteSpace(serverEl.GetString()))
            return ToolJson.Error("'server' is required.");

        var action = actionEl.GetString()!;
        var serverName = serverEl.GetString()!;

        if (!_servers.TryGetValue(serverName, out var serverConfig))
            return ToolJson.Error($"MCP server '{serverName}' not found. Available: {string.Join(", ", _servers.Keys)}");

        return action switch
        {
            "list_tools" => await ListToolsAsync(serverName, serverConfig, ct),
            "call_tool" => await CallToolAsync(root, serverName, serverConfig, ct),
            _ => ToolJson.Error($"Unknown action '{action}'. Supported: list_tools, call_tool")
        };
    }

    public IReadOnlyList<CapabilityDescriptor> GetServerDescriptors()
    {
        return _servers
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => new CapabilityDescriptor
            {
                Id = $"mcp_server:{pair.Key}",
                Kind = CapabilityKind.McpServer,
                Name = pair.Key,
                Description = BuildServerDescription(pair.Key, pair.Value),
                Visibility = CapabilityVisibility.OnDemand,
                Source = pair.Value.Endpoint,
                EstimatedPromptTokens = EstimateDescriptorTokens(pair.Key, pair.Value)
            })
            .ToList();
    }

    public McpToolCatalog GetCachedToolCatalog()
    {
        var snapshot = _toolCatalogCache.ToDictionary(
            pair => pair.Key,
            pair => pair.Value,
            StringComparer.OrdinalIgnoreCase);

        return snapshot.Count == 0 ? McpToolCatalog.Empty : new McpToolCatalog(snapshot);
    }

    public void SeedToolCatalog(string serverName, IEnumerable<McpToolDescriptor> tools)
    {
        if (string.IsNullOrWhiteSpace(serverName))
            return;

        var normalized = tools
            .Where(tool => !string.IsNullOrWhiteSpace(tool.Name))
            .Select(tool => tool.Normalize())
            .ToList();

        if (normalized.Count == 0)
            return;

        _toolCatalogCache[serverName.Trim()] = normalized;
    }

    private async ValueTask<string> ListToolsAsync(string serverName, McpServerConfig config, CancellationToken ct)
    {
        var client = await GetOrCreateClientAsync(serverName, config, ct);
        var result = await client.ListToolsAsync(cancellationToken: ct);
        _toolCatalogCache[serverName] = result
            .Select(t => new McpToolDescriptor
            {
                Name = t.Name,
                Description = t.Description ?? ""
            }.Normalize())
            .ToList();

        var tools = result.Select(t => new
        {
            t.Name,
            t.Description
        }).ToArray();

        return ToolJson.Serialize(new { server = serverName, tools });
    }

    private async ValueTask<string> CallToolAsync(JsonElement root, string serverName, McpServerConfig config, CancellationToken ct)
    {
        var toolName = root.GetString("tool_name");
        if (string.IsNullOrWhiteSpace(toolName))
            return ToolJson.Error("'tool_name' is required for call_tool action.");

        var client = await GetOrCreateClientAsync(serverName, config, ct);

        Dictionary<string, object?>? arguments = null;
        if (root.TryGetProperty("arguments", out var argsEl) && argsEl.ValueKind == JsonValueKind.Object)
        {
            arguments = new Dictionary<string, object?>();
            foreach (var prop in argsEl.EnumerateObject())
            {
                arguments[prop.Name] = prop.Value.ValueKind switch
                {
                    JsonValueKind.String => prop.Value.GetString(),
                    JsonValueKind.Number => prop.Value.TryGetInt64(out var l) ? l : prop.Value.GetDouble(),
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    JsonValueKind.Null => null,
                    _ => prop.Value.GetRawText()
                };
            }
        }

        var result = await client.CallToolAsync(toolName, arguments, cancellationToken: ct);
        var textContents = result.Content
            .OfType<TextContentBlock>()
            .Select(c => c.Text)
            .ToArray();

        var textContent = textContents.Length > 0 ? string.Join("\n", textContents) : "";
        var isError = result.IsError == true;

        return ToolJson.Serialize(new
        {
            server = serverName,
            tool = toolName,
            content = textContent,
            isError
        });
    }

    private async Task<McpClient> GetOrCreateClientAsync(string serverName, McpServerConfig config, CancellationToken ct)
    {
        if (_clients.TryGetValue(serverName, out var existingClient))
            return existingClient;

        var transportMode = config.TransportMode.ToLowerInvariant() switch
        {
            "sse" => HttpTransportMode.Sse,
            "streamablehttp" => HttpTransportMode.StreamableHttp,
            _ => HttpTransportMode.AutoDetect
        };

        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(config.Endpoint),
            TransportMode = transportMode,
            ConnectionTimeout = TimeSpan.FromSeconds(config.TimeoutSeconds)
        });

        var client = await McpClient.CreateAsync(transport, cancellationToken: ct);
        _clients[serverName] = client;
        return client;
    }

    private static string BuildServerDescription(string serverName, McpServerConfig config)
    {
        return $"MCP server '{serverName}' at {config.Endpoint} using {config.TransportMode} transport.";
    }

    private static int EstimateDescriptorTokens(string serverName, McpServerConfig config)
    {
        var text = $"{serverName} {config.Endpoint} {config.TransportMode}";
        return Math.Max(1, text.Length / 4);
    }
}
