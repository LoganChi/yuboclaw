using System.Collections.Concurrent;
using System.Text.Json;

namespace Yubo.AI.Claw;

/// <summary>
/// 基于文件系统的持久化 Memory 存储。
///
/// 目录结构：
///   {StoragePath}/
///     sessions/{id}.json    — 对话历史 + 运行时状态
///     notes/{key-path}.md   — Agent 的长期记忆（key 中的 : → 目录分隔符）
///     archive/              — 过期数据归档
///
/// 损坏隔离：Session JSON 解析失败时重命名为 .corrupt-{timestamp}。
/// </summary>
public sealed class FileMemoryStore : IMemoryStore
{
    private readonly string _sessionsDir;
    private readonly string _notesDir;
    private readonly string _archiveDir;
    private readonly MemoryConfig _config;
    private readonly ConcurrentDictionary<string, Session> _sessionCache = new(StringComparer.Ordinal);
    private readonly MemorySearchIndex _searchIndex;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = null
    };

    public FileMemoryStore(MemoryConfig config)
    {
        _config = config;
        var root = Path.GetFullPath(config.StoragePath);
        _sessionsDir = Path.Combine(root, "sessions");
        _notesDir = Path.Combine(root, "notes");
        _archiveDir = Path.Combine(root, "archive");
        _searchIndex = new MemorySearchIndex(_notesDir);

        Directory.CreateDirectory(_sessionsDir);
        Directory.CreateDirectory(_notesDir);
        Directory.CreateDirectory(_archiveDir);
    }

    // ── Session 操作 ──────────────────────────────────────────

    public async ValueTask<Session?> GetSessionAsync(string sessionId, CancellationToken ct)
    {
        if (_sessionCache.TryGetValue(sessionId, out var cached))
            return cached;

        var filePath = GetSessionPath(sessionId);
        if (!File.Exists(filePath))
            return null;

        var dto = await ReadSessionFileAsync(filePath, ct);
        if (dto is null)
            return null; // 文件损坏已隔离

        var session = Session.FromDto(dto);
        _sessionCache[sessionId] = session;
        return session;
    }

    public async ValueTask SaveSessionAsync(Session session, CancellationToken ct)
    {
        var dto = session.ToDto();
        var filePath = GetSessionPath(session.Id);
        var tmpPath = filePath + ".tmp";

        var json = JsonSerializer.Serialize(dto, JsonOptions);
        await File.WriteAllTextAsync(tmpPath, json, ct);
        File.Move(tmpPath, filePath, overwrite: true);

        _sessionCache[session.Id] = session;
    }

    public ValueTask DeleteSessionAsync(string sessionId, CancellationToken ct)
    {
        _sessionCache.TryRemove(sessionId, out _);
        var filePath = GetSessionPath(sessionId);
        if (File.Exists(filePath))
        {
            File.Delete(filePath);
        }
        return ValueTask.CompletedTask;
    }

    public ValueTask<IReadOnlyList<string>> ListSessionIdsAsync(CancellationToken ct)
    {
        var ids = Directory.GetFiles(_sessionsDir, "*.json")
            .Select(f => Path.GetFileNameWithoutExtension(f))
            .Where(id => !string.IsNullOrEmpty(id))
            .ToArray();
        return new(ids);
    }

    // ── Note 操作 ─────────────────────────────────────────────

    public async ValueTask<string?> LoadNoteAsync(string key, CancellationToken ct)
    {
        ValidateNoteKey(key);
        var filePath = KeyToNotePath(key);
        if (!File.Exists(filePath))
            return null;

        return await File.ReadAllTextAsync(filePath, ct);
    }

    public async ValueTask SaveNoteAsync(string key, string content, CancellationToken ct)
    {
        ValidateNoteKey(key);
        var filePath = KeyToNotePath(key);
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);

        await File.WriteAllTextAsync(filePath, content, ct);
        _searchIndex.Update(key, content);
    }

    public ValueTask DeleteNoteAsync(string key, CancellationToken ct)
    {
        ValidateNoteKey(key);
        var filePath = KeyToNotePath(key);
        if (File.Exists(filePath))
        {
            File.Delete(filePath);
        }
        _searchIndex.Remove(key);
        return ValueTask.CompletedTask;
    }

    public ValueTask<IReadOnlyList<string>> ListNotesWithPrefixAsync(string prefix, CancellationToken ct)
    {
        if (!Directory.Exists(_notesDir))
            return new(new List<string>());

        var results = new List<string>();
        foreach (var file in Directory.EnumerateFiles(_notesDir, "*.md", SearchOption.AllDirectories))
        {
            var key = FileToKey(file);
            if (key is not null && key.StartsWith(prefix, StringComparison.Ordinal))
            {
                results.Add(key);
            }
        }

        results.Sort(StringComparer.Ordinal);
        return new(results);
    }

    // ── 搜索与维护 ────────────────────────────────────────────

    public ValueTask<IReadOnlyList<NoteSearchResult>> SearchNotesAsync(
        string query, string? prefix, int limit, CancellationToken ct)
    {
        var results = _searchIndex.Search(query, prefix, limit);
        return new(results);
    }

    public async ValueTask<int> SweepAsync(CancellationToken ct)
    {
        var deleted = 0;

        // 清理过期 Session
        if (_config.Retention.SessionTtl.HasValue)
        {
            deleted += await SweepSessionsAsync(_config.Retention.SessionTtl.Value, ct);
        }

        // 清理过期 Note
        if (_config.Retention.NoteTtl.HasValue)
        {
            deleted += await SweepNotesAsync(_config.Retention.NoteTtl.Value, ct);
        }

        return deleted;
    }

    // ── 内部方法 ──────────────────────────────────────────────

    private ValueTask<int> SweepSessionsAsync(TimeSpan ttl, CancellationToken ct)
    {
        var deleted = 0;
        var cutoff = DateTimeOffset.UtcNow - ttl;

        foreach (var file in Directory.EnumerateFiles(_sessionsDir, "*.json"))
        {
            try
            {
                var lastWrite = File.GetLastWriteTimeUtc(file);
                if (lastWrite < cutoff.UtcDateTime)
                {
                    if (_config.Retention.ArchiveBeforeDelete)
                    {
                        var archivePath = Path.Combine(_archiveDir, Path.GetFileName(file));
                        File.Move(file, archivePath, overwrite: true);
                    }
                    else
                    {
                        File.Delete(file);
                    }
                    deleted++;
                }
            }
            catch
            {
                // 文件被占用或不可访问，跳过
            }
        }

        // 清理缓存中的过期项
        foreach (var kvp in _sessionCache)
        {
            ct.ThrowIfCancellationRequested();
            var filePath = GetSessionPath(kvp.Key);
            if (!File.Exists(filePath))
            {
                _sessionCache.TryRemove(kvp.Key, out _);
            }
        }

        return new ValueTask<int>(deleted);
    }

    private ValueTask<int> SweepNotesAsync(TimeSpan ttl, CancellationToken ct)
    {
        var deleted = 0;
        var cutoff = DateTimeOffset.UtcNow - ttl;

        foreach (var file in Directory.EnumerateFiles(_notesDir, "*.md", SearchOption.AllDirectories))
        {
            try
            {
                var lastWrite = File.GetLastWriteTimeUtc(file);
                if (lastWrite < cutoff.UtcDateTime)
                {
                    if (_config.Retention.ArchiveBeforeDelete)
                    {
                        var relative = Path.GetRelativePath(_notesDir, file);
                        var archivePath = Path.Combine(_archiveDir, relative);
                        Directory.CreateDirectory(Path.GetDirectoryName(archivePath)!);
                        File.Move(file, archivePath, overwrite: true);
                    }
                    else
                    {
                        File.Delete(file);
                    }

                    var key = FileToKey(file);
                    if (key is not null) _searchIndex.Remove(key);
                    deleted++;
                }
            }
            catch
            {
                // 跳过
            }
        }

        return new ValueTask<int>(deleted);
    }

    /// <summary>
    /// 读取 Session JSON 文件。解析失败时隔离为 .corrupt 文件。
    /// </summary>
    private async ValueTask<SessionDto?> ReadSessionFileAsync(string filePath, CancellationToken ct)
    {
        try
        {
            var json = await File.ReadAllTextAsync(filePath, ct);
            return JsonSerializer.Deserialize<SessionDto>(json, JsonOptions);
        }
        catch (JsonException)
        {
            IsolateCorruptFile(filePath);
            return null;
        }
    }

    private static void IsolateCorruptFile(string filePath)
    {
        try
        {
            var corruptName = $"{filePath}.corrupt-{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}";
            File.Move(filePath, corruptName);
        }
        catch
        {
            // 隔离失败也不阻塞主流程
        }
    }

    private string GetSessionPath(string sessionId)
    {
        var safeName = sessionId.Replace(':', '_');
        return Path.Combine(_sessionsDir, $"{safeName}.json");
    }

    /// <summary>
    /// Note key → 文件路径。user:pref → notes/user/pref.md
    /// </summary>
    private string KeyToNotePath(string key)
    {
        var parts = key.Split(':');
        var path = Path.Combine(_notesDir, Path.Combine(parts) + ".md");
        // 安全检查：确保路径在 notes 目录内
        var fullPath = Path.GetFullPath(path);
        if (!fullPath.StartsWith(Path.GetFullPath(_notesDir), StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"Note key '{key}' resolves to path outside notes directory.");
        return fullPath;
    }

    /// <summary>
    /// 文件路径 → Note key。notes/user/pref.md → user:pref
    /// </summary>
    private string? FileToKey(string filePath)
    {
        var relative = Path.GetRelativePath(_notesDir, filePath);
        var extension = Path.GetExtension(relative);
        if (!string.Equals(extension, ".md", StringComparison.OrdinalIgnoreCase))
            return null;

        var withoutExt = relative[..^extension.Length];
        return withoutExt.Replace(Path.DirectorySeparatorChar, ':')
            .Replace(Path.AltDirectorySeparatorChar, ':');
    }

    private static void ValidateNoteKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
            throw new ArgumentException("Note key cannot be empty.");

        if (key.Contains("..", StringComparison.Ordinal))
            throw new ArgumentException($"Note key '{key}' contains path traversal.");

        foreach (var part in key.Split(':'))
        {
            if (string.IsNullOrWhiteSpace(part))
                throw new ArgumentException($"Note key '{key}' contains empty segment.");
        }
    }
}
