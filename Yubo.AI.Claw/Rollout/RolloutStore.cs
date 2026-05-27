using System.Collections.Concurrent;

namespace Yubo.AI.Claw;

/// <summary>
/// Rollout 文件管理器。管理 JSONL 文件的创建、恢复和路径查找。
/// </summary>
public sealed class RolloutStore
{
    private readonly string _rolloutDir;
    private readonly ConcurrentDictionary<string, RolloutWriter> _writers = new(StringComparer.Ordinal);

    public RolloutStore(string storagePath)
    {
        _rolloutDir = Path.Combine(storagePath, "rollouts");
        Directory.CreateDirectory(_rolloutDir);
    }

    /// <summary>为新会话创建 RolloutWriter（写入 JSONL 文件）。</summary>
    public RolloutWriter CreateWriter(string sessionId)
    {
        var path = GetRolloutPath(sessionId);
        var writer = new RolloutWriter(path);

        // 写入首行：SessionMeta
        writer.Enqueue(new SessionMetaItem { SessionId = sessionId });

        _writers[sessionId] = writer;
        return writer;
    }

    /// <summary>恢复已有会话的 RolloutWriter（append 模式）。</summary>
    public RolloutWriter? ResumeWriter(string sessionId)
    {
        var path = GetRolloutPath(sessionId);
        if (!File.Exists(path))
            return null;

        var writer = new RolloutWriter(path);
        _writers[sessionId] = writer;
        return writer;
    }

    /// <summary>获取或创建 RolloutWriter。如果文件存在则 resume，否则 create。线程安全。</summary>
    public RolloutWriter GetOrCreateWriter(string sessionId)
    {
        return _writers.GetOrAdd(sessionId, id =>
        {
            var path = GetRolloutPath(id);
            if (File.Exists(path))
            {
                var writer = new RolloutWriter(path);
                return writer;
            }

            var newWriter = new RolloutWriter(path);
            newWriter.Enqueue(new SessionMetaItem { SessionId = id });
            return newWriter;
        });
    }

    /// <summary>获取 Rollout 文件路径。</summary>
    public string? GetRolloutPath(string sessionId)
    {
        return Path.Combine(_rolloutDir, $"{sessionId}.jsonl");
    }

    /// <summary>检查指定会话是否有 Rollout 文件。</summary>
    public bool HasRollout(string sessionId)
    {
        var path = GetRolloutPath(sessionId);
        return path is not null && File.Exists(path);
    }

    /// <summary>列出所有 Rollout 文件对应的 Session ID。</summary>
    public IReadOnlyList<string> ListSessionIds()
    {
        if (!Directory.Exists(_rolloutDir))
            return Array.Empty<string>();

        return Directory.GetFiles(_rolloutDir, "*.jsonl")
            .Select(f => Path.GetFileNameWithoutExtension(f))
            .Where(id => !string.IsNullOrEmpty(id))
            .ToList();
    }

    /// <summary>关闭并释放指定会话的 Writer。</summary>
    public async ValueTask CloseWriterAsync(string sessionId)
    {
        if (_writers.TryRemove(sessionId, out var writer))
        {
            await writer.FlushAsync();
            await writer.DisposeAsync();
        }
    }

    /// <summary>关闭所有 Writer（应用关闭时调用）。</summary>
    public async ValueTask CloseAllAsync()
    {
        foreach (var kvp in _writers)
        {
            try
            {
                await kvp.Value.FlushAsync();
                await kvp.Value.DisposeAsync();
            }
            catch
            {
                // 关闭时忽略错误
            }
        }
        _writers.Clear();
    }
}
