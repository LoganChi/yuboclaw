namespace Yubo.AI.Claw;

public interface ITool
{
    string Name { get; }
    string Description { get; }
    string ParameterSchema { get; }
    ValueTask<string> ExecuteAsync(string argumentsJson, CancellationToken ct);
}
