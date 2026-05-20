namespace Yubo.AI.Claw;

/// <summary>
/// PDF 读取配置。
/// </summary>
public sealed class PdfReadConfig
{
    public int MaxPages { get; init; } = 50;
    public int MaxOutputChars { get; init; } = 100_000;
}
