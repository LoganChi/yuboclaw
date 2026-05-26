using System.Text.Json;

namespace Yubo.AI.Claw;

/// <summary>
/// ask_user 工具。AI 主动向用户提问并等待回答，用于澄清歧义、确认技术选型等场景。
/// 对齐 Codex 的 RequestUserInputHandler 设计。
///
/// 核心机制：通过构造函数注入的 _askFunc 委托实现异步等待。
/// 工具阻塞 → 委托发送问题到前端 → 用户回答 → 委托返回 → 工具恢复。
/// </summary>
public sealed class AskUserTool : IToolWithContext
{
    private readonly Func<AskUserArgs, string, CancellationToken, ValueTask<AskUserResponse>> _askFunc;

    public AskUserTool(Func<AskUserArgs, string, CancellationToken, ValueTask<AskUserResponse>> askFunc)
        => _askFunc = askFunc;

    public string Name => "ask_user";
    public ToolExposure Exposure => ToolExposure.OnDemand;
    public string Description =>
        "Ask the user 1-3 questions to clarify ambiguity or confirm decisions. " +
        "Each question must include 2-4 concrete options. " +
        "Use when the goal is ambiguous, there are multiple technical approaches, " +
        "or a key decision needs user confirmation.";

    public string ParameterSchema => """
        {
            "type": "object",
            "properties": {
                "questions": {
                    "type": "array",
                    "description": "Questions to ask the user. Prefer 1 and do not exceed 3.",
                    "items": {
                        "type": "object",
                        "properties": {
                            "id": {
                                "type": "string",
                                "description": "Stable identifier for mapping answers (snake_case)."
                            },
                            "header": {
                                "type": "string",
                                "description": "Short header label (12 or fewer chars)."
                            },
                            "question": {
                                "type": "string",
                                "description": "Single-sentence prompt shown to the user."
                            },
                            "options": {
                                "type": "array",
                                "description": "Provide 2-4 mutually exclusive choices. Put the recommended option first and suffix its label with '(Recommended)'.",
                                "items": {
                                    "type": "object",
                                    "properties": {
                                        "label": {
                                            "type": "string",
                                            "description": "User-facing label (1-5 words)."
                                        },
                                        "description": {
                                            "type": "string",
                                            "description": "One short sentence explaining impact/tradeoff if selected."
                                        }
                                    },
                                    "required": ["label", "description"]
                                }
                            }
                        },
                        "required": ["id", "header", "question", "options"]
                    }
                }
            },
            "required": ["questions"]
        }
        """;

    public ValueTask<string> ExecuteAsync(string argumentsJson, CancellationToken ct)
        => new(ToolJson.Error("ask_user requires execution context."));

    public async ValueTask<string> ExecuteAsync(string argumentsJson, ToolExecutionContext context, CancellationToken ct)
    {
        var args = ParseAndValidate(argumentsJson);
        if (args is null)
            return ToolJson.Error("Failed to parse ask_user arguments.");

        var callId = context.ToolName ?? "ask_user";
        var response = await _askFunc(args, callId, ct);
        return ToolJson.Serialize(response);
    }

    /// <summary>
    /// 解析并校验参数。对齐 Codex 的 normalize_request_user_input_args。
    /// 规则：每个问题必须有非空 options。
    /// </summary>
    private static AskUserArgs? ParseAndValidate(string argumentsJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
            var root = doc.RootElement;

            if (!root.TryGetProperty("questions", out var questionsEl) || questionsEl.ValueKind != JsonValueKind.Array)
                return null;

            var questions = new List<AskUserQuestion>();
            foreach (var qEl in questionsEl.EnumerateArray())
            {
                var id = qEl.GetString("id") ?? "";
                var header = qEl.GetString("header") ?? "";
                var question = qEl.GetString("question") ?? "";

                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(question))
                    return null;

                if (!qEl.TryGetProperty("options", out var optionsEl) || optionsEl.ValueKind != JsonValueKind.Array)
                    return null;

                var options = new List<AskUserQuestionOption>();
                foreach (var oEl in optionsEl.EnumerateArray())
                {
                    var label = oEl.GetString("label") ?? "";
                    var desc = oEl.GetString("description") ?? "";
                    if (string.IsNullOrWhiteSpace(label))
                        return null;
                    options.Add(new AskUserQuestionOption { Label = label, Description = desc });
                }

                if (options.Count == 0)
                    return null;

                questions.Add(new AskUserQuestion
                {
                    Id = id,
                    Header = header,
                    Question = question,
                    Options = options.ToArray()
                });
            }

            if (questions.Count == 0)
                return null;

            return new AskUserArgs { Questions = questions.ToArray() };
        }
        catch
        {
            return null;
        }
    }
}
