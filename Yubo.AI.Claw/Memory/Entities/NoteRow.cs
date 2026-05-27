namespace Yubo.AI.Claw;

/// <summary>
/// Agent 长期记忆。对应 SQLite notes 表。
/// 替代 notes/*.md 文件系统存储。
/// </summary>
public class NoteRow
{
    /// <summary>Note 唯一标识（如 "goal:abc123"）。</summary>
    public string Key { get; set; } = "";

    /// <summary>Note 内容（Markdown 文本）。</summary>
    public string Content { get; set; } = "";

    /// <summary>Unix 毫秒时间戳。</summary>
    public long UpdatedAt { get; set; }
}
