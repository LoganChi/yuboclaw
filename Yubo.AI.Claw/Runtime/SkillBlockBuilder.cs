using System.Text;

namespace Yubo.AI.Claw;

/// <summary>
/// 把当前会话/消息匹配到的 skill 正文拼成可注入 Orchestrator 阶段 prompt 的文本块。
/// </summary>
/// <remarks>
/// Orchestrator（报告/PPT）绕过 TurnContextAssembler，skill 系统不会自动注入。
/// 这个类让阶段 LLM 也能看到主题专用 skill 的操作指引（如腾讯行情接口、宏观热点数据源），
/// 否则 stock-data 等 skill 的具体 URL 模板/参数约定永远到不了 LLM 上下文。
/// </remarks>
public static class SkillBlockBuilder
{
    /// <summary>
    /// 用 <see cref="SkillSelector"/> 按当前 userMessage 匹配 skill，返回拼好的指令块。
    /// </summary>
    /// <remarks>
    /// <c>PreferFullSkillSet=false</c> 走打分制，只挑命中 triggers/tags 的 skill：
    /// 通用主题（不命中任何 skill）返回空字符串；主题专用 skill 才会被注入。
    /// </remarks>
    /// <param name="headerLine">
    /// 拼到 skill 列表前的标题行。两个 Orchestrator 阶段暴露的工具集不同
    /// （报告同时有 web_search+web_fetch，PPT 仅 web_fetch），让调用方传入更准确的措辞，
    /// 避免在此处硬编码导致文案失真。
    /// </param>
    public static string BuildSkillBlock(
        Session session,
        string userMessage,
        IReadOnlyList<SkillDefinition> allSkills,
        string headerLine)
    {
        if (allSkills.Count == 0) return "";

        var request = TurnContextRequest.FromSession(session, userMessage, preferFullSkillSet: false);
        var matched = new SkillSelector().SelectSkills(request, allSkills);

        if (matched.Count == 0) return "";

        var sb = new StringBuilder();
        sb.AppendLine();
        sb.AppendLine(headerLine);
        foreach (var skill in matched)
        {
            sb.AppendLine("---");
            sb.AppendLine($"# 技能：{skill.Name}");
            sb.AppendLine(skill.Instructions);
        }
        sb.AppendLine("---");
        return sb.ToString();
    }

    /// <summary>
    /// 调用方没有明确的 userMessage 时（如 PPT 整理阶段，触发消息在 session 历史里），
    /// 取 session 最近一条用户消息作为当前消息。
    /// </summary>
    /// <remarks>
    /// 这里只取最后一条；<see cref="TurnContextRequest.FromSession"/> 内部已会取最近 3 条
    /// 填到 <c>RecentUserMessages</c> 给 SkillSelector 做上下文加分，调用方不必重复处理。
    /// </remarks>
    public static string BuildSkillBlockFromRecent(
        Session session,
        IReadOnlyList<SkillDefinition> allSkills,
        string headerLine)
    {
        var lastUserMessage = session.GetUserMessages()
            .Select(turn => turn.Content)
            .LastOrDefault() ?? "";
        return BuildSkillBlock(session, lastUserMessage, allSkills, headerLine);
    }
}
