namespace Yubo.AI.Claw;

/// <summary>
/// 工具注册中心：统一管理工具的注册、查找、列表。
/// 替代 Dictionary&lt;string, ITool&gt; 散落在各处的模式。
/// </summary>
public sealed class ToolRegistry
{
    private readonly Dictionary<string, ITool> _tools = new();

    public void Register(ITool tool)
    {
        _tools[tool.Name] = tool;
    }

    public void RegisterRange(IEnumerable<ITool> tools)
    {
        foreach (var tool in tools)
        {
            Register(tool);
        }
    }

    public bool TryGet(string name, out ITool? tool) => _tools.TryGetValue(name, out tool);

    public IReadOnlyList<ITool> Tools => _tools.Values.ToList().AsReadOnly();

    public IEnumerable<string> ToolNames => _tools.Keys;

    public int Count => _tools.Count;

    public void Clear() => _tools.Clear();
}
