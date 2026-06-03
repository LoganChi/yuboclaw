using Microsoft.Extensions.Configuration;

namespace Yubo.AI.Claw.Tests;

public class McpSelectorTests
{
    [Fact]
    public void CapabilityCatalog_Create_IncludesMcpServerDescriptors()
    {
        var tools = new List<ITool>
        {
            new McpNativeTool(new Dictionary<string, McpServerConfig>
            {
                ["feishu-docs"] = new() { Endpoint = "https://mcp.example.com/feishu", TransportMode = "Sse" }
            })
        };

        var catalog = CapabilityCatalog.Create([], [], tools);

        var descriptor = Assert.Single(catalog.OfKind(CapabilityKind.McpServer));
        Assert.Equal("mcp_server:feishu-docs", descriptor.Id);
        Assert.Equal("feishu-docs", descriptor.Name);
        Assert.Equal("https://mcp.example.com/feishu", descriptor.Source);
    }

    [Fact]
    public void McpToolCatalog_FromConfiguration_ProducesToolCapabilities()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["McpToolCatalog:feishu-docs:0:Name"] = "create_doc",
                ["McpToolCatalog:feishu-docs:0:Description"] = "Create a Feishu document",
                ["McpToolCatalog:feishu-docs:0:Tags:0"] = "document",
                ["McpToolCatalog:feishu-docs:0:Triggers:0"] = "飞书",
                ["McpToolCatalog:feishu-docs:0:InputHints:0"] = "title"
            })
            .Build();

        var toolCatalog = McpToolCatalog.FromConfiguration(config);
        var descriptors = toolCatalog.ToCapabilityDescriptors();

        var descriptor = Assert.Single(descriptors);
        Assert.Equal(CapabilityKind.McpTool, descriptor.Kind);
        Assert.Equal("mcp_tool:feishu-docs:create_doc", descriptor.Id);
        Assert.Equal("feishu-docs.create_doc", descriptor.Name);
    }

    [Fact]
    public void CapabilityCatalog_Create_MergesStaticAndCachedMcpTools()
    {
        var mcpTool = new McpNativeTool(new Dictionary<string, McpServerConfig>
        {
            ["feishu-docs"] = new() { Endpoint = "https://mcp.example.com/feishu" }
        });
        mcpTool.SeedToolCatalog("feishu-docs", [
            new McpToolDescriptor
            {
                Name = "create_doc",
                Description = "Create a document"
            }
        ]);

        var staticCatalog = new McpToolCatalog(new Dictionary<string, IReadOnlyList<McpToolDescriptor>>
        {
            ["feishu-docs"] = [
                new McpToolDescriptor
                {
                    Name = "append_block",
                    Description = "Append a block"
                }
            ]
        });

        var catalog = CapabilityCatalog.Create([], [], [mcpTool], staticCatalog);

        var tools = catalog.OfKind(CapabilityKind.McpTool).Select(x => x.Name).OrderBy(x => x).ToList();
        Assert.Equal(["feishu-docs.append_block", "feishu-docs.create_doc"], tools);
    }

    [Fact]
    public void CapabilityCatalog_Create_UsesCachedMcpToolsWithoutStaticCatalog()
    {
        var mcpTool = new McpNativeTool(new Dictionary<string, McpServerConfig>
        {
            ["feishu-docs"] = new() { Endpoint = "https://mcp.example.com/feishu" }
        });
        mcpTool.SeedToolCatalog("feishu-docs", [
            new McpToolDescriptor
            {
                Name = "create_doc",
                Description = "Create a document from refreshed MCP catalog",
                Tags = ["document"],
                Triggers = ["create doc"]
            }
        ]);

        var catalog = CapabilityCatalog.Create([], [], [mcpTool]);

        var descriptor = Assert.Single(catalog.OfKind(CapabilityKind.McpTool));
        Assert.Equal("mcp_tool:feishu-docs:create_doc", descriptor.Id);
        Assert.Equal("feishu-docs.create_doc", descriptor.Name);
        Assert.Equal("feishu-docs", descriptor.Source);
        Assert.Contains("document", descriptor.Tags);
        Assert.Contains("create doc", descriptor.Triggers);
    }

    [Fact]
    public void CapabilityCatalog_Create_PrefersCachedMcpTool_WhenStaticCatalogHasDuplicate()
    {
        var mcpTool = new McpNativeTool(new Dictionary<string, McpServerConfig>
        {
            ["feishu-docs"] = new() { Endpoint = "https://mcp.example.com/feishu" }
        });
        mcpTool.SeedToolCatalog("feishu-docs", [
            new McpToolDescriptor
            {
                Name = "create_doc",
                Description = "Dynamic refreshed description",
                Tags = ["dynamic"]
            }
        ]);

        var staticCatalog = new McpToolCatalog(new Dictionary<string, IReadOnlyList<McpToolDescriptor>>
        {
            ["feishu-docs"] = [
                new McpToolDescriptor
                {
                    Name = "create_doc",
                    Description = "Static fallback description",
                    Tags = ["static"]
                }
            ]
        });

        var catalog = CapabilityCatalog.Create([], [], [mcpTool], staticCatalog);

        var descriptor = Assert.Single(catalog.OfKind(CapabilityKind.McpTool));
        Assert.Contains("Dynamic refreshed description", descriptor.Description);
        Assert.Contains("dynamic", descriptor.Tags);
        Assert.DoesNotContain("static", descriptor.Tags);
    }

    [Fact]
    public void SelectCapabilities_ExcludesServer_WhenProfileDisablesIt()
    {
        var selector = new McpSelector();
        var catalog = new CapabilityCatalog([
            new CapabilityDescriptor
            {
                Id = "mcp_server:feishu-docs",
                Kind = CapabilityKind.McpServer,
                Name = "feishu-docs",
                Description = "Feishu MCP server"
            }
        ]);

        var result = selector.SelectCapabilities(
            new TurnContextRequest { Message = "帮我写飞书文档" },
            catalog,
            new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
            {
                ["feishu-docs"] = false
            });

        Assert.Empty(result.Capabilities);
        Assert.Contains(result.Decisions, d => d.Target == "feishu-docs" && d.Action == "exclude");
    }

    [Fact]
    public void SelectCapabilities_IncludesServer_WhenMessageMatchesKeywords()
    {
        var selector = new McpSelector();
        var catalog = new CapabilityCatalog([
            new CapabilityDescriptor
            {
                Id = "mcp_server:feishu-docs",
                Kind = CapabilityKind.McpServer,
                Name = "feishu-docs",
                Description = "Feishu MCP server"
            },
            new CapabilityDescriptor
            {
                Id = "mcp_server:calendar-bot",
                Kind = CapabilityKind.McpServer,
                Name = "calendar-bot",
                Description = "Calendar MCP server"
            }
        ]);

        var result = selector.SelectCapabilities(
            new TurnContextRequest { Message = "把分析结果整理到飞书文档里" },
            catalog);

        Assert.Single(result.Capabilities);
        Assert.Equal("feishu-docs", result.Capabilities[0].Name);
        Assert.Contains(result.Decisions, d => d.Target == "feishu-docs" && d.Action == "index");
        Assert.Contains(result.Decisions, d => d.Target == "calendar-bot" && d.Action == "exclude");
    }

    [Fact]
    public void SelectCapabilities_IncludesMcpTool_WhenToolKeywordsMatch()
    {
        var selector = new McpSelector();
        var catalog = new CapabilityCatalog([
            new CapabilityDescriptor
            {
                Id = "mcp_tool:feishu-docs:create_doc",
                Kind = CapabilityKind.McpTool,
                Name = "feishu-docs.create_doc",
                Description = "Create Feishu doc",
                Tags = ["document"],
                Triggers = ["创建文档", "飞书"]
            }
        ]);

        var result = selector.SelectCapabilities(
            new TurnContextRequest { Message = "请帮我创建飞书文档并写入摘要" },
            catalog);

        var capability = Assert.Single(result.Capabilities);
        Assert.Equal("feishu-docs.create_doc", capability.Name);
        Assert.Contains(result.Decisions, d => d.Target == "feishu-docs.create_doc" && d.Action == "index");
    }

    [Fact]
    public void SelectCapabilities_IncludesRecentlyActivatedMcpCapability_WhenCurrentMessageIsWeak()
    {
        var selector = new McpSelector();
        var catalog = new CapabilityCatalog([
            new CapabilityDescriptor
            {
                Id = "mcp_tool:feishu-docs:create_doc",
                Kind = CapabilityKind.McpTool,
                Name = "feishu-docs.create_doc",
                Description = "Create Feishu doc"
            }
        ]);

        var result = selector.SelectCapabilities(
            new TurnContextRequest
            {
                Message = "继续",
                RecentActivatedMcpCapabilities = ["feishu-docs.create_doc"]
            },
            catalog);

        var capability = Assert.Single(result.Capabilities);
        Assert.Equal("feishu-docs.create_doc", capability.Name);
        Assert.Contains(result.Decisions, d => d.Target == "feishu-docs.create_doc" && d.Reason.Contains("recently activated", StringComparison.OrdinalIgnoreCase));
    }
}
