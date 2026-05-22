using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Yubo.AI.Claw;

/// <summary>
/// 工具类共享的 JSON 序列化配置和辅助方法。
/// 所有 IToolWithContext 实现应使用此工具类保持输出格式一致。
/// </summary>
internal static class ToolJson
{
    /// <summary>
    /// 统一的序列化选项：camelCase 属性名 + 枚举序列化为 camelCase 字符串。
    /// 使用宽松编码器保持非 ASCII 字符可读性（AI 工具输出需要人类可读）。
    /// </summary>
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    /// <summary>
    /// 序列化对象为 JSON 字符串。
    /// </summary>
    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    /// <summary>
    /// 生成标准错误 JSON：{"error":"message"}。
    /// </summary>
    public static string Error(string message) => Serialize(new { error = message });

    /// <summary>
    /// 从 JsonElement 中安全获取字符串属性值。
    /// </summary>
    public static string? GetString(this JsonElement root, string name)
        => root.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString()
            : null;

    /// <summary>
    /// 从 JsonElement 中安全获取整型属性值。
    /// </summary>
    public static int? GetInt(this JsonElement root, string name)
        => root.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var v)
            ? v
            : null;
}
