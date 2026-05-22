using System.Text.Json;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Calendar.v3;
using Google.Apis.Calendar.v3.Data;
using Google.Apis.Services;

namespace Yubo.AI.Claw;

/// <summary>
/// Google Calendar 集成工具。支持列出、创建、更新、删除日历事件。
/// 使用服务账号认证，适合自动化场景。
/// </summary>
public sealed class CalendarTool : ITool, IToolActionDescriptorProvider
{
    private readonly CalendarConfig _config;

    public CalendarTool() : this(new CalendarConfig()) { }
    public CalendarTool(CalendarConfig config) => _config = config;

    public string Name => "calendar";
    public string Description =>
        "Google Calendar integration. List, create, update, and delete calendar events. " +
        "Requires GOOGLE_SERVICE_ACCOUNT_JSON credentials.";
    public string ParameterSchema => """
        {
            "type": "object",
            "properties": {
                "action": {
                    "type": "string",
                    "enum": ["list", "create", "update", "delete"],
                    "description": "The action to perform"
                },
                "start": { "type": "string", "description": "Start time ISO 8601 (e.g. 2026-01-01T10:00:00)" },
                "end": { "type": "string", "description": "End time ISO 8601" },
                "summary": { "type": "string", "description": "Event title" },
                "description": { "type": "string", "description": "Event description" },
                "event_id": { "type": "string", "description": "Event ID (for update/delete)" },
                "max_results": { "type": "integer", "description": "Max events to return (default 10)" }
            },
            "required": ["action"]
        }
        """;

    public ToolActionDescriptor ResolveActionDescriptor(string argumentsJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(argumentsJson);
            var action = doc.RootElement.TryGetProperty("action", out var a) ? a.GetString() ?? "" : "";

            return action switch
            {
                "create" or "update" or "delete" =>
                    new() { IsMutation = true, RequiresApproval = true, Summary = $"Calendar {action}" },
                _ => new() { IsMutation = false, RequiresApproval = false, Summary = $"Calendar {action}" }
            };
        }
        catch
        {
            return new() { IsMutation = false, Summary = "Calendar (unknown action)" };
        }
    }

    public async ValueTask<string> ExecuteAsync(string argumentsJson, CancellationToken ct)
    {
        var credential = ResolveCredentials();
        if (credential is null)
            return ToolJson.Error("Google Calendar credentials not configured. Set CalendarConfig.ServiceAccountJson or GOOGLE_SERVICE_ACCOUNT_JSON env var.");

        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
        var root = doc.RootElement;

        if (!root.TryGetProperty("action", out var actionEl) || string.IsNullOrWhiteSpace(actionEl.GetString()))
            return ToolJson.Error("'action' is required.");

        var action = actionEl.GetString()!;

        using var service = new CalendarService(new BaseClientService.Initializer
        {
            HttpClientInitializer = credential,
            ApplicationName = "Yubo.AI.Claw"
        });

        return await (action switch
        {
            "list" => ListEventsAsync(service, root, ct),
            "create" => CreateEventAsync(service, root, ct),
            "update" => UpdateEventAsync(service, root, ct),
            "delete" => DeleteEventAsync(service, root, ct),
            _ => new ValueTask<string>(ToolJson.Error($"Unknown action '{action}'. Supported: list, create, update, delete"))
        });
    }

    private GoogleCredential? ResolveCredentials()
    {
        var json = !string.IsNullOrWhiteSpace(_config.ServiceAccountJson) ? _config.ServiceAccountJson
            : Environment.GetEnvironmentVariable("GOOGLE_SERVICE_ACCOUNT_JSON");

        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            return GoogleCredential.FromJson(json)
                .CreateScoped(CalendarService.Scope.Calendar);
        }
        catch
        {
            return null;
        }
    }

    private async ValueTask<string> ListEventsAsync(CalendarService service, JsonElement root, CancellationToken ct)
    {
        var request = service.Events.List(_config.CalendarId);
        request.MaxResults = root.GetInt("max_results") ?? 10;
        request.OrderBy = EventsResource.ListRequest.OrderByEnum.StartTime;
        request.SingleEvents = true;
        request.TimeMinDateTimeOffset = DateTimeOffset.Now;
        request.TimeMaxDateTimeOffset = DateTimeOffset.Now.AddDays(30);

        var events = await request.ExecuteAsync(ct);

        var items = events.Items?.Select(e => new
        {
            e.Id,
            e.Summary,
            Start = e.Start?.DateTimeDateTimeOffset?.ToString("o"),
            End = e.End?.DateTimeDateTimeOffset?.ToString("o"),
            e.Status
        }).ToArray() ?? [];

        return ToolJson.Serialize(new { items });
    }

    private async ValueTask<string> CreateEventAsync(CalendarService service, JsonElement root, CancellationToken ct)
    {
        var summary = root.GetString("summary");
        if (string.IsNullOrWhiteSpace(summary))
            return ToolJson.Error("'summary' is required for create action.");

        var startStr = root.GetString("start");
        var endStr = root.GetString("end");
        if (string.IsNullOrWhiteSpace(startStr) || string.IsNullOrWhiteSpace(endStr))
            return ToolJson.Error("'start' and 'end' are required for create action (ISO 8601 format).");

        var newEvent = new Event
        {
            Summary = summary,
            Description = root.GetString("description"),
            Start = new EventDateTime { DateTimeDateTimeOffset = DateTimeOffset.Parse(startStr) },
            End = new EventDateTime { DateTimeDateTimeOffset = DateTimeOffset.Parse(endStr) }
        };

        var request = service.Events.Insert(newEvent, _config.CalendarId);
        var result = await request.ExecuteAsync(ct);

        return ToolJson.Serialize(new { result.Id, result.Summary, result.HtmlLink, status = "created" });
    }

    private async ValueTask<string> UpdateEventAsync(CalendarService service, JsonElement root, CancellationToken ct)
    {
        var eventId = root.GetString("event_id");
        if (string.IsNullOrWhiteSpace(eventId))
            return ToolJson.Error("'event_id' is required for update action.");

        // 先获取现有事件
        var getRequest = service.Events.Get(_config.CalendarId, eventId);
        var existingEvent = await getRequest.ExecuteAsync(ct);

        // 更新字段
        if (root.TryGetProperty("summary", out _))
            existingEvent.Summary = root.GetString("summary");
        if (root.TryGetProperty("description", out _))
            existingEvent.Description = root.GetString("description");
        if (root.TryGetProperty("start", out _))
            existingEvent.Start = new EventDateTime { DateTimeDateTimeOffset = DateTimeOffset.Parse(root.GetString("start")!) };
        if (root.TryGetProperty("end", out _))
            existingEvent.End = new EventDateTime { DateTimeDateTimeOffset = DateTimeOffset.Parse(root.GetString("end")!) };

        var updateRequest = service.Events.Update(existingEvent, _config.CalendarId, eventId);
        var result = await updateRequest.ExecuteAsync(ct);

        return ToolJson.Serialize(new { result.Id, result.Summary, result.HtmlLink, status = "updated" });
    }

    private async ValueTask<string> DeleteEventAsync(CalendarService service, JsonElement root, CancellationToken ct)
    {
        var eventId = root.GetString("event_id");
        if (string.IsNullOrWhiteSpace(eventId))
            return ToolJson.Error("'event_id' is required for delete action.");

        var request = service.Events.Delete(_config.CalendarId, eventId);
        await request.ExecuteAsync(ct);

        return ToolJson.Serialize(new { eventId, status = "deleted" });
    }
}
