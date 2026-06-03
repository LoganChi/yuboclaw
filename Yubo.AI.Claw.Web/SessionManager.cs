using System.Collections.Concurrent;
using Yubo.AI.Claw;

namespace Yubo.AI.Claw.Web;

public sealed class SessionManager
{
    private readonly IMemoryStore _store;
    private readonly RolloutStore? _rolloutStore;
    private readonly ConcurrentDictionary<string, Session> _cache = new(StringComparer.Ordinal);

    public SessionManager(IMemoryStore store, RolloutStore? rolloutStore = null)
    {
        _store = store;
        _rolloutStore = rolloutStore;
    }

    public async ValueTask<Session> GetOrCreateAsync(
        string sessionId,
        string channelId,
        string senderId,
        CancellationToken ct)
    {
        if (_cache.TryGetValue(sessionId, out var cached))
            return cached;

        if (_rolloutStore is not null)
        {
            var factory = _rolloutStore.GetDbContextFactory();
            var reconstructed = await RolloutReconstructor.ReconstructAsync(factory, sessionId, ct);
            if (reconstructed is not null)
            {
                await PatchMetadataFromStoreAsync(reconstructed, ct);
                _cache[sessionId] = reconstructed;
                return reconstructed;
            }
        }

        var stored = await _store.GetSessionAsync(sessionId, ct);
        if (stored is not null)
        {
            _cache[sessionId] = stored;
            return stored;
        }

        var session = Session.WithId(sessionId, channelId, senderId);
        _cache[sessionId] = session;
        return session;
    }

    public async ValueTask SaveAsync(Session session, CancellationToken ct)
    {
        session.TryAutoTitle();
        _cache[session.Id] = session;
        await _store.SaveSessionAsync(session, ct);
    }

    public async ValueTask DeleteAsync(string sessionId, CancellationToken ct)
    {
        _cache.TryRemove(sessionId, out _);
        await _store.DeleteSessionAsync(sessionId, ct);
    }

    public async ValueTask<Session?> TryLoadAsync(string sessionId, CancellationToken ct)
    {
        if (_cache.TryGetValue(sessionId, out var cached))
            return cached;

        if (_rolloutStore is not null)
        {
            var factory = _rolloutStore.GetDbContextFactory();
            var reconstructed = await RolloutReconstructor.ReconstructAsync(factory, sessionId, ct);
            if (reconstructed is not null)
            {
                await PatchMetadataFromStoreAsync(reconstructed, ct);
                _cache[sessionId] = reconstructed;
                return reconstructed;
            }
        }

        var stored = await _store.GetSessionAsync(sessionId, ct);
        if (stored is not null)
        {
            _cache[sessionId] = stored;
            return stored;
        }

        return null;
    }

    public Session? TryGetCached(string sessionId)
    {
        return _cache.TryGetValue(sessionId, out var session) ? session : null;
    }

    public IReadOnlyList<Session> GetAllCached()
    {
        return _cache.Values.ToArray();
    }

    public async ValueTask<IReadOnlyList<string>> ListAllSessionIdsAsync(CancellationToken ct)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);

        foreach (var id in _cache.Keys)
            ids.Add(id);

        var storeIds = await _store.ListSessionIdsAsync(ct);
        foreach (var id in storeIds)
            ids.Add(id);

        if (_rolloutStore is not null)
        {
            var rolloutIds = await _rolloutStore.ListSessionIdsAsync(ct);
            foreach (var id in rolloutIds)
                ids.Add(id);
        }

        return ids.ToArray();
    }

    public async ValueTask<IReadOnlyList<RolloutItem>> ReadRolloutAsync(string sessionId, CancellationToken ct)
    {
        if (_rolloutStore is null)
            return [];

        var factory = _rolloutStore.GetDbContextFactory();
        return await RolloutReader.ReadAllAsync(factory, sessionId, ct);
    }

    private async ValueTask PatchMetadataFromStoreAsync(Session session, CancellationToken ct)
    {
        var stored = await _store.GetSessionAsync(session.Id, ct);
        if (stored is not null)
        {
            if (!string.IsNullOrEmpty(stored.Title))
                session.SetTitle(stored.Title);

            if (!string.IsNullOrEmpty(stored.PromptProfileId) || !string.IsNullOrEmpty(stored.SessionPromptNote))
                session.SetPromptBinding(stored.PromptProfileId, stored.SessionPromptNote);
        }

        if (string.IsNullOrEmpty(session.Title))
            session.TryAutoTitle();
    }
}
