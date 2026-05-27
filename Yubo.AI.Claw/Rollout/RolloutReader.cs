using System.Text.Json;

namespace Yubo.AI.Claw;

/// <summary>
/// JSONL Rollout 文件读取器。
/// </summary>
public sealed class RolloutReader
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = null
    };

    /// <summary>读取 JSONL 文件中的所有 RolloutItem。</summary>
    public static async ValueTask<List<RolloutItem>> ReadAllAsync(string filePath, CancellationToken ct)
    {
        if (!File.Exists(filePath))
            return [];

        var items = new List<RolloutItem>();
        await foreach (var line in File.ReadLinesAsync(filePath, ct))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;

            try
            {
                var item = JsonSerializer.Deserialize<RolloutItem>(line, JsonOptions);
                if (item is not null)
                    items.Add(item);
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException)
            {
                // 跳过无法解析的行
            }
        }

        return items;
    }
}
