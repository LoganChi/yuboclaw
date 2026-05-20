using System.Text.RegularExpressions;

namespace Yubo.AI.Claw;

/// <summary>
/// 脱敏管道：通过正则规则将工具返回结果中的敏感信息替换为遮蔽标记。
/// 用于工具结果传回 LLM 之前。
/// </summary>
public sealed class RedactionPipeline
{
    private readonly List<(Regex Pattern, string Replacement)> _rules = [];

    /// <summary>添加一条正则脱敏规则。</summary>
    public void AddPattern(string pattern, string replacement)
    {
        _rules.Add((new Regex(pattern, RegexOptions.Compiled), replacement));
    }

    /// <summary>对所有规则执行脱敏替换。</summary>
    public string Redact(string input)
    {
        foreach (var (pattern, replacement) in _rules)
        {
            input = pattern.Replace(input, replacement);
        }

        return input;
    }
}
