namespace Yubo.AI.Claw;

public sealed class PptResult
{
    public bool Success { get; init; }
    public string? Summary { get; init; }
    public string? PptFilePath { get; init; }
    public string? PptFileUrl { get; init; }
    public string? ErrorMessage { get; init; }

    public static PptResult Failed(string error) => new()
    {
        Success = false,
        ErrorMessage = error
    };
}
