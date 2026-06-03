using System.Text.Json;
using Yubo.AI.Claw;

namespace Yubo.AI.Claw.Web.Endpoints;

public static class PromptManagementApiEndpoints
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public static void MapPromptManagementApi(
        this WebApplication app,
        PromptManagementService promptManagementService,
        SessionManager sessionManager,
        GoalStore goalStore,
        Func<CancellationToken, ValueTask> reloadPromptAssets)
    {
        app.MapGet("/api/prompt-management/catalog", () =>
        {
            return Results.Ok(promptManagementService.GetCatalogSnapshot());
        });

        app.MapGet("/api/prompt-management/profiles", async (CancellationToken ct) =>
        {
            var profiles = await promptManagementService.ListProfilesAsync(ct);
            return Results.Ok(profiles);
        });

        app.MapGet("/api/prompt-management/profiles/{id}", async (string id, CancellationToken ct) =>
        {
            var profile = await promptManagementService.TryGetProfileAsync(id, ct);
            return profile is null
                ? Results.NotFound(new { Error = "Profile not found." })
                : Results.Ok(profile);
        });

        app.MapPost("/api/prompt-management/profiles", async (HttpContext ctx, CancellationToken ct) =>
        {
            using var reader = new StreamReader(ctx.Request.Body);
            var body = await reader.ReadToEndAsync(ct);
            var profile = JsonSerializer.Deserialize<PromptProfile>(body, JsonOptions);
            if (profile is null || string.IsNullOrWhiteSpace(profile.Id) || string.IsNullOrWhiteSpace(profile.Name))
                return Results.BadRequest(new { Error = "Profile id and name are required." });

            var saved = await promptManagementService.SaveProfileAsync(profile, ct);
            return Results.Ok(saved);
        });

        app.MapPut("/api/prompt-management/profiles/{id}", async (HttpContext ctx, string id, CancellationToken ct) =>
        {
            using var reader = new StreamReader(ctx.Request.Body);
            var body = await reader.ReadToEndAsync(ct);
            var profile = JsonSerializer.Deserialize<PromptProfile>(body, JsonOptions);
            if (profile is null)
                return Results.BadRequest(new { Error = "Invalid profile body." });

            var saved = await promptManagementService.SaveProfileAsync(WithId(profile, id), ct);
            return Results.Ok(saved);
        });

        app.MapDelete("/api/prompt-management/profiles/{id}", async (string id, CancellationToken ct) =>
        {
            var deleted = await promptManagementService.DeleteProfileAsync(id, ct);
            return deleted
                ? Results.Ok(new { Deleted = true })
                : Results.BadRequest(new { Error = "Profile not found or cannot be deleted." });
        });

        app.MapPost("/api/prompt-management/profiles/{id}/preview", async (HttpContext ctx, string id, CancellationToken ct) =>
        {
            var profile = await promptManagementService.TryGetProfileAsync(id, ct);
            if (profile is null)
                return Results.NotFound(new { Error = "Profile not found." });

            using var reader = new StreamReader(ctx.Request.Body);
            var body = await reader.ReadToEndAsync(ct);
            var request = string.IsNullOrWhiteSpace(body)
                ? null
                : JsonSerializer.Deserialize<PromptPreviewRequest>(body, JsonOptions);

            Session? session = null;
            Goal? goal = null;
            if (!string.IsNullOrWhiteSpace(request?.SessionId))
            {
                session = await sessionManager.TryLoadAsync(request.SessionId, ct);
                if (session is not null)
                    goal = await goalStore.LoadAsync(session.Id, ct);
            }

            var preview = await promptManagementService.BuildPreviewAsync(
                id,
                request?.Message,
                request?.SessionPromptNote,
                request?.PreferFullSkillSet ?? false,
                session,
                goal,
                ct);
            return Results.Ok(preview);
        });

        app.MapGet("/api/prompt-management/sessions/{id}/binding", async (string id, CancellationToken ct) =>
        {
            var session = await sessionManager.TryLoadAsync(id, ct);
            if (session is null)
                return Results.NotFound(new { Error = "Session not found." });

            return Results.Ok(new
            {
                SessionId = session.Id,
                ProfileId = session.PromptProfileId,
                SessionPromptNote = session.SessionPromptNote
            });
        });

        app.MapPut("/api/prompt-management/sessions/{id}/binding", async (HttpContext ctx, string id, CancellationToken ct) =>
        {
            using var reader = new StreamReader(ctx.Request.Body);
            var body = await reader.ReadToEndAsync(ct);
            var request = JsonSerializer.Deserialize<PromptBindingRequest>(body, JsonOptions);
            if (request is null || string.IsNullOrWhiteSpace(request.ProfileId))
                return Results.BadRequest(new { Error = "ProfileId is required." });

            var profile = await promptManagementService.TryGetProfileAsync(request.ProfileId, ct);
            if (profile is null)
                return Results.BadRequest(new { Error = "Profile not found." });

            var session = await sessionManager.GetOrCreateAsync(id, "desktop", id, ct);
            session.SetPromptBinding(request.ProfileId, request.SessionPromptNote);
            await sessionManager.SaveAsync(session, ct);

            return Results.Ok(new
            {
                SessionId = session.Id,
                ProfileId = session.PromptProfileId,
                SessionPromptNote = session.SessionPromptNote
            });
        });

        app.MapPost("/api/prompt-management/reload", async (CancellationToken ct) =>
        {
            await reloadPromptAssets(ct);
            return Results.Ok(new { Reloaded = true });
        });

        app.MapPost("/api/prompt-management/mcp/refresh", async (CancellationToken ct) =>
        {
            var result = await promptManagementService.RefreshMcpCatalogAsync(ct);
            await reloadPromptAssets(ct);
            return Results.Ok(result);
        });
    }

    private static PromptProfile WithId(PromptProfile profile, string id)
    {
        return new PromptProfile
        {
            Id = id,
            Name = profile.Name,
            Description = profile.Description,
            BasePromptOverride = profile.BasePromptOverride,
            EnabledPromptModules = profile.EnabledPromptModules,
            DisabledPromptModules = profile.DisabledPromptModules,
            EnabledSkills = profile.EnabledSkills,
            DisabledSkills = profile.DisabledSkills,
            ToolExposureOverrides = profile.ToolExposureOverrides,
            McpServerOverrides = profile.McpServerOverrides,
            ModuleOrder = profile.ModuleOrder,
            Notes = profile.Notes,
            UpdatedAt = profile.UpdatedAt
        };
    }

    private sealed record PromptPreviewRequest(string? Message, string? SessionId, string? SessionPromptNote, bool? PreferFullSkillSet);
    private sealed record PromptBindingRequest(string? ProfileId, string? SessionPromptNote);
}
