using System.Text.Json;

namespace Yubo.AI.Claw;

/// <summary>
/// 工具参数解析辅助类。减少手写 JsonDocument.Parse + GetString 样板代码。
/// </summary>
internal static class ToolArgumentParser
{
    /// <summary>
    /// 解析工具参数 JSON 并反序列化为指定类型。
    /// 失败时返回 null 并输出 error message。
    /// </summary>
    public static T? Parse<T>(string argumentsJson, out string? error) where T : class
    {
        error = null;
        try
        {
            return JsonSerializer.Deserialize<T>(argumentsJson, ToolJson.Options);
        }
        catch (JsonException ex)
        {
            error = $"Invalid arguments: {ex.Message}";
            return null;
        }
    }
}
