namespace Yubo.AI.Claw;

/// <summary>
/// 哨兵替换服务：在发送给 LLM 之前，将敏感值替换为占位符，
/// 在执行工具之前，将占位符还原为真实值。
/// </summary>
public sealed class SentinelSubstitutionService
{
    private readonly Dictionary<string, string> _sentinels = new();

    /// <summary>注册一个哨兵：name 是占位符名称，value 是真实敏感值。</summary>
    public void Register(string name, string value)
    {
        _sentinels[name] = value;
    }

    /// <summary>
    /// 将输入中的真实敏感值替换为 {{NAME}} 占位符。
    /// 用于用户消息发送给 LLM 之前。
    /// </summary>
    public string Substitute(string input)
    {
        foreach (var (name, value) in _sentinels)
        {
            if (!string.IsNullOrEmpty(value))
            {
                input = input.Replace(value, $"{{{{{name}}}}}", StringComparison.Ordinal);
            }
        }

        return input;
    }

    /// <summary>
    /// 将占位符 {{NAME}} 还原为真实值。
    /// 用于工具执行前还原 LLM 生成的参数。
    /// </summary>
    public string Restore(string input)
    {
        foreach (var (name, value) in _sentinels)
        {
            if (!string.IsNullOrEmpty(value))
            {
                input = input.Replace($"{{{{{name}}}}}", value, StringComparison.Ordinal);
            }
        }

        return input;
    }

    /// <summary>获取所有已注册的哨兵名称。</summary>
    public IEnumerable<string> SentinelNames => _sentinels.Keys;
}
