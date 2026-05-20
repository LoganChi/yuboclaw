using System.Collections.Concurrent;

namespace Yubo.AI.Claw;

/// <summary>
/// Notes 搜索索引。延迟加载，首次搜索时从磁盘扫描 .md 文件建索引。
/// 后续通过 Update / Remove 增量维护。
/// </summary>
internal sealed class MemorySearchIndex
{
    private readonly ConcurrentDictionary<string, string> _index = new(StringComparer.Ordinal);
    private readonly string _notesRoot;
    private int _built; // 0 = not built, 1 = built

    public MemorySearchIndex(string notesRoot)
    {
        _notesRoot = notesRoot;
    }

    public void Update(string key, string content)
    {
        _index[key] = content;
    }

    public void Remove(string key)
    {
        _index.TryRemove(key, out _);
    }

    public IReadOnlyList<NoteSearchResult> Search(string query, string? prefix, int limit)
    {
        EnsureIndex();

        var terms = Tokenize(query);
        var results = new List<NoteSearchResult>();

        foreach (var (key, content) in _index)
        {
            if (results.Count >= limit * 2) break; // 多取一些，排序后截取
            if (!string.IsNullOrEmpty(prefix) && !key.StartsWith(prefix, StringComparison.Ordinal))
                continue;

            var score = ComputeScore(content, terms);
            if (score > 0)
            {
                results.Add(new NoteSearchResult
                {
                    Key = key,
                    Content = TruncateContent(content, 300),
                    Score = score
                });
            }
        }

        results.Sort((a, b) => b.Score.CompareTo(a.Score));
        return results.Take(limit).ToList();
    }

    private void EnsureIndex()
    {
        if (Interlocked.CompareExchange(ref _built, 1, 0) == 0)
        {
            BuildIndex();
        }
    }

    private void BuildIndex()
    {
        if (!Directory.Exists(_notesRoot)) return;

        foreach (var file in Directory.EnumerateFiles(_notesRoot, "*.md", SearchOption.AllDirectories))
        {
            var key = FileToKey(file);
            if (key is null) continue;

            try
            {
                var content = File.ReadAllText(file);
                _index.TryAdd(key, content);
            }
            catch
            {
                // 读取失败则跳过
            }
        }
    }

    /// <summary>
    /// 文件路径 → Note key。
    /// notes/user/pref.md → user:pref
    /// </summary>
    private string? FileToKey(string filePath)
    {
        var relative = Path.GetRelativePath(_notesRoot, filePath);
        var extension = Path.GetExtension(relative);
        if (!string.Equals(extension, ".md", StringComparison.OrdinalIgnoreCase))
            return null;

        var withoutExt = relative[..^extension.Length];
        return withoutExt.Replace(Path.DirectorySeparatorChar, ':')
            .Replace(Path.AltDirectorySeparatorChar, ':');
    }

    private static double ComputeScore(string content, string[] terms)
    {
        var lower = content.ToLowerInvariant();
        var matchCount = terms.Count(t => lower.Contains(t));
        return matchCount == 0 ? 0 : (double)matchCount / terms.Length;
    }

    private static string[] Tokenize(string query)
    {
        return query.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.ToLowerInvariant())
            .ToArray();
    }

    private static string TruncateContent(string s, int max) =>
        s.Length <= max ? s : s[..max] + "…";
}
