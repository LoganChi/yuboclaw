namespace Yubo.AI.Claw;

public interface IMemoryStore
{
    // Session 操作
    ValueTask<Session?> GetSessionAsync(string sessionId, CancellationToken ct);
    ValueTask SaveSessionAsync(Session session, CancellationToken ct);
    ValueTask DeleteSessionAsync(string sessionId, CancellationToken ct);
    ValueTask<IReadOnlyList<string>> ListSessionIdsAsync(CancellationToken ct);

    // Note 操作
    ValueTask<string?> LoadNoteAsync(string key, CancellationToken ct);
    ValueTask SaveNoteAsync(string key, string content, CancellationToken ct);
    ValueTask DeleteNoteAsync(string key, CancellationToken ct);
    ValueTask<IReadOnlyList<string>> ListNotesWithPrefixAsync(string prefix, CancellationToken ct);

    // Note 批量操作
    async ValueTask<IReadOnlyList<(string Key, string Content)>> LoadNotesWithPrefixAsync(string prefix, CancellationToken ct)
    {
        var keys = await ListNotesWithPrefixAsync(prefix, ct);
        var results = new List<(string, string)>();
        foreach (var key in keys)
        {
            var content = await LoadNoteAsync(key, ct);
            if (content is not null)
                results.Add((key, content));
        }
        return results;
    }

    // 搜索与维护
    ValueTask<IReadOnlyList<NoteSearchResult>> SearchNotesAsync(string query, string? prefix, int limit, CancellationToken ct);
    ValueTask<int> SweepAsync(CancellationToken ct);
}

/// <summary>
/// Note 搜索结果。
/// </summary>
public sealed class NoteSearchResult
{
    public required string Key { get; init; }
    public required string Content { get; init; }
    public double Score { get; init; }
}
