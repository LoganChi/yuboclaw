using System.IO.Compression;
using System.Text.Json;

namespace Yubo.AI.Claw.Web.Endpoints;

public static class SkillStoreApiEndpoints
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private static readonly HttpClient InstallHttp = new(new HttpClientHandler
    {
        // Respect system proxy but allow direct connections for GitHub
        UseProxy = true,
        AutomaticDecompression = System.Net.DecompressionMethods.All
    })
    {
        DefaultRequestHeaders = { { "User-Agent", "Yubo.AI.Claw-SkillStore/1.0" } },
        Timeout = TimeSpan.FromSeconds(120)
    };

    public static void MapSkillStoreApi(
        this WebApplication app,
        string skillsDir,
        Func<CancellationToken, ValueTask> reloadPromptAssets)
    {
        var storePrefix = "store-";

        // POST /api/skill-store/install
        app.MapPost("/api/skill-store/install", async (HttpContext ctx, CancellationToken ct) =>
        {
            using var reader = new StreamReader(ctx.Request.Body);
            var body = await reader.ReadToEndAsync(ct);
            var req = JsonSerializer.Deserialize<SkillStoreInstallRequest>(body, JsonOptions);

            if (req is null || string.IsNullOrWhiteSpace(req.Identifier))
                return Results.BadRequest(new { Error = "Identifier is required." });

            var safeId = SanitizeDirectoryName(req.Identifier);
            var skillDir = Path.Combine(skillsDir, $"{storePrefix}{safeId}");
            var metaFile = Path.Combine(skillDir, "meta.json");

            var github = ParseGithubSource(req.GithubSource);
            List<string>? downloadedFiles = null;

            if (github is not null)
            {
                // Download entire skill directory from GitHub via ZIP
                var (owner, repo, gitRef, skillPath) = github.Value;

                // Validate skill path (no path traversal)
                if (Path.IsPathRooted(skillPath) || skillPath.Contains(".."))
                    return Results.BadRequest(new { Error = "Invalid skill path." });

                // If target already exists, remove it first (reinstall)
                if (Directory.Exists(skillDir))
                    Directory.Delete(skillDir, true);

                var tmpDir = Path.Combine(Path.GetTempPath(), $"yubo-claw-install-{Guid.NewGuid():N}");
                try
                {
                    Directory.CreateDirectory(tmpDir);
                    downloadedFiles = await DownloadAndExtractSkillAsync(
                        owner, repo, gitRef, skillPath, skillDir, tmpDir, ct);
                }
                catch (Exception ex)
                {
                    // Clean up on failure
                    if (Directory.Exists(skillDir))
                        try { Directory.Delete(skillDir, true); } catch { }
                    return Results.BadRequest(new { Error = $"GitHub download failed: {ex.Message}" });
                }
                finally
                {
                    if (Directory.Exists(tmpDir))
                        try { Directory.Delete(tmpDir, true); } catch { }
                }
            }
            else
            {
                // Original logic: write SKILL.md from Content field
                Directory.CreateDirectory(skillDir);
                var skillFile = Path.Combine(skillDir, "SKILL.md");
                var content = BuildSkillMd(req);

                // Retry up to 3 times to handle concurrent writes from multiple sync requests
                for (var attempt = 0; attempt < 3; attempt++)
                {
                    try
                    {
                        await File.WriteAllTextAsync(skillFile, content, ct);
                        break;
                    }
                    catch (IOException) when (attempt < 2)
                    {
                        await Task.Delay(200 * (attempt + 1), ct);
                    }
                }
            }

            // Write meta.json（重试 3 次：与 SKILL.md 一致，规避并发/杀软文件锁）
            var meta = new SkillStoreMeta
            {
                Identifier = req.Identifier,
                Name = req.Name ?? req.Identifier,
                Description = req.Description ?? "",
                Category = req.Category ?? "",
                Version = req.Version ?? "",
                Author = req.Author ?? "",
                SourceUrl = req.GithubSource ?? "",
                InstalledAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            };
            var metaJson = JsonSerializer.Serialize(meta,
                new JsonSerializerOptions { WriteIndented = true });
            for (var attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    await File.WriteAllTextAsync(metaFile, metaJson, ct);
                    break;
                }
                catch (IOException) when (attempt < 2)
                {
                    await Task.Delay(200 * (attempt + 1), ct);
                }
            }

            await reloadPromptAssets(ct);

            return Results.Ok(new { Installed = true, req.Identifier, Files = downloadedFiles });
        });

        // DELETE /api/skill-store/{identifier}
        app.MapDelete("/api/skill-store/{identifier}", async (string identifier, CancellationToken ct) =>
        {
            var safeId = SanitizeDirectoryName(identifier);
            var skillDir = Path.Combine(skillsDir, $"{storePrefix}{safeId}");

            if (!Directory.Exists(skillDir))
                return Results.NotFound(new { Error = "Skill not found in store." });

            try
            {
                Directory.Delete(skillDir, recursive: true);
            }
            catch (Exception ex)
            {
                return Results.BadRequest(new { Error = $"Failed to delete skill directory: {ex.Message}" });
            }

            await reloadPromptAssets(ct);

            return Results.Ok(new { Uninstalled = true, Identifier = identifier });
        });

        // PATCH /api/skill-store/{identifier}/enabled
        // 只改 meta.json 的 Enabled 字段，不删目录、不动 SKILL.md/scripts。
        // SkillLoader 在 reload 时读到 Enabled=false 就跳过这个 skill，AI 立刻用不上。
        app.MapPatch("/api/skill-store/{identifier}/enabled", async (HttpContext ctx, string identifier, CancellationToken ct) =>
        {
            var safeId = SanitizeDirectoryName(identifier);
            var skillDir = Path.Combine(skillsDir, $"{storePrefix}{safeId}");
            var metaFile = Path.Combine(skillDir, "meta.json");

            if (!File.Exists(metaFile))
                return Results.NotFound(new { Error = "Skill meta not found in store." });

            // 读 body：{ "enabled": true/false }
            using var reader = new StreamReader(ctx.Request.Body);
            var body = await reader.ReadToEndAsync(ct);
            bool? enabled;
            try
            {
                var patch = JsonSerializer.Deserialize<EnabledPatchRequest>(body, JsonOptions);
                enabled = patch?.Enabled;
            }
            catch
            {
                return Results.BadRequest(new { Error = "Invalid JSON body." });
            }
            if (enabled is null)
                return Results.BadRequest(new { Error = "'enabled' field is required (boolean)." });

            // 读现有 meta.json → 改 Enabled → 写回。带 3 次重试规避文件锁。
            SkillStoreMeta? meta = null;
            for (var attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    var json = await File.ReadAllTextAsync(metaFile, ct);
                    meta = JsonSerializer.Deserialize<SkillStoreMeta>(json, JsonOptions);
                    break;
                }
                catch (IOException) when (attempt < 2)
                {
                    await Task.Delay(200 * (attempt + 1), ct);
                }
                catch (JsonException)
                {
                    return Results.BadRequest(new { Error = "Existing meta.json is malformed." });
                }
            }
            if (meta is null)
                return Results.BadRequest(new { Error = "Failed to read existing meta.json." });

            if (meta.Enabled == enabled)
                return Results.Ok(new { Identifier = identifier, Enabled = enabled }); // 幂等：无变化直接返回

            meta.Enabled = enabled.Value;
            var metaJson = JsonSerializer.Serialize(meta,
                new JsonSerializerOptions { WriteIndented = true });

            for (var attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    await File.WriteAllTextAsync(metaFile, metaJson, ct);
                    break;
                }
                catch (IOException) when (attempt < 2)
                {
                    await Task.Delay(200 * (attempt + 1), ct);
                }
            }

            await reloadPromptAssets(ct);

            return Results.Ok(new { Identifier = identifier, Enabled = enabled });
        });

        // GET /api/skill-store/installed
        app.MapGet("/api/skill-store/installed", () =>
        {
            if (!Directory.Exists(skillsDir))
                return Results.Ok(Array.Empty<SkillStoreMeta>());

            var result = new List<SkillStoreMeta>();
            foreach (var dir in Directory.GetDirectories(skillsDir))
            {
                var dirName = Path.GetFileName(dir);
                if (!dirName.StartsWith(storePrefix)) continue;

                var metaFile = Path.Combine(dir, "meta.json");
                if (!File.Exists(metaFile)) continue;

                try
                {
                    var json = File.ReadAllText(metaFile);
                    var meta = JsonSerializer.Deserialize<SkillStoreMeta>(json, JsonOptions);
                    if (meta is not null)
                        result.Add(meta);
                }
                catch
                {
                    // skip malformed meta.json
                }
            }

            return Results.Ok(result);
        });

        // GET /api/skill-store/list?repo=owner/repo&path=skills&ref=main
        app.MapGet("/api/skill-store/list", async (string? repo, string? path, string? @ref, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(repo))
                return Results.BadRequest(new { Error = "repo is required (owner/repo format)." });

            var gitRef = @ref ?? "main";
            var skillPath = string.IsNullOrWhiteSpace(path) ? "skills" : path;
            var apiUrl = $"https://api.github.com/repos/{repo}/contents/{skillPath}?ref={Uri.EscapeDataString(gitRef)}";

            try
            {
                var json = await InstallHttp.GetStringAsync(apiUrl, ct);
                using var doc = JsonDocument.Parse(json);

                if (doc.RootElement.ValueKind != JsonValueKind.Array)
                    return Results.Ok(Array.Empty<object>());

                var skills = new List<object>();
                foreach (var item in doc.RootElement.EnumerateArray())
                {
                    var type = item.TryGetProperty("type", out var t) ? t.GetString() : null;
                    var name = item.TryGetProperty("name", out var n) ? n.GetString() : null;
                    if (type == "dir" && name is not null)
                    {
                        skills.Add(new { Name = name, FullName = $"{repo}/{skillPath}/{name}" });
                    }
                }

                return Results.Ok(skills);
            }
            catch (Exception ex)
            {
                return Results.BadRequest(new { Error = $"Failed to list skills: {ex.Message}" });
            }
        });
    }

    // ── GitHub source parsing ──────────────────────────────────────

    /// <summary>
    /// Parse "owner/repo/path" or a full GitHub URL into components.
    /// Returns null if input is empty/invalid.
    /// </summary>
    private static (string Owner, string Repo, string Ref, string Path)? ParseGithubSource(string? source)
    {
        if (string.IsNullOrWhiteSpace(source)) return null;

        // Full URL: https://github.com/owner/repo[/tree/ref/path]
        if (source.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase))
        {
            var uri = new Uri(source);
            var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length < 2) return null;

            var owner = segments[0];
            var repo = segments[1];
            var gitRef = "main";
            var subPath = "";

            if (segments.Length > 2)
            {
                if (segments[2] is "tree" or "blob")
                {
                    if (segments.Length < 4) return null;
                    gitRef = segments[3];
                    subPath = string.Join('/', segments[4..]);
                }
                else
                {
                    subPath = string.Join('/', segments[2..]);
                }
            }

            // 允许 skill 位于仓库根目录（subPath 为空）。
            // 之前的 return null 会让 last30days-skill 这类"仓库根=skill"的情况走到 Content-only 分支，
            // 结果只写 SKILL.md，丢失所有 scripts/。
            return (owner, repo, gitRef, subPath);
        }

        // Shorthand: "owner/repo/path[?ref=branch]" 或 "owner/repo"（仓库根=skill）
        var refBranch = "main";
        var pathPart = source;
        var qIdx = source.IndexOf('?');
        if (qIdx >= 0)
        {
            pathPart = source[..qIdx];
            var query = source[(qIdx + 1)..];
            if (query.StartsWith("ref=", StringComparison.Ordinal))
                refBranch = query[4..];
        }

        var parts = pathPart.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return null;

        // parts.Length == 2：仓库根即 skill，subPath 为空。
        var subPathFromShorthand = parts.Length > 2 ? string.Join('/', parts[2..]) : "";
        return (parts[0], parts[1], refBranch, subPathFromShorthand);
    }

    // ── ZIP download + extract (Codex pattern) ─────────────────────

    /// <summary>
    /// Download repo ZIP from codeload.github.com, extract the skill subdirectory,
    /// and copy it to the target directory.
    /// Returns a list of all installed file/directory names.
    /// </summary>
    private static async Task<List<string>> DownloadAndExtractSkillAsync(
        string owner, string repo, string gitRef, string skillPath,
        string targetDir, string tmpDir, CancellationToken ct)
    {
        // 1. Download ZIP
        var zipUrl = $"https://codeload.github.com/{owner}/{repo}/zip/{Uri.EscapeDataString(gitRef)}";
        var zipBytes = await InstallHttp.GetByteArrayAsync(zipUrl, ct);

        // 2. Write ZIP to temp and extract
        var zipPath = Path.Combine(tmpDir, "repo.zip");
        await File.WriteAllBytesAsync(zipPath, zipBytes, ct);

        using var zipStream = new FileStream(zipPath, FileMode.Open, FileAccess.Read);
        using var zipArchive = new ZipArchive(zipStream, ZipArchiveMode.Read);

        // Find the top-level directory in the archive
        var topDirs = zipArchive.Entries
            .Where(e => e.FullName.Contains('/'))
            .Select(e => e.FullName.Split('/')[0])
            .Distinct()
            .ToList();
        if (topDirs.Count == 0)
            throw new InvalidOperationException("Downloaded archive was empty.");
        var archiveRoot = topDirs[0];

        // 3. Build the expected prefix: "{archiveRoot}/{skillPath}/"
        // 当 skillPath 为空（skill 在仓库根）时，prefix 就是 "{archiveRoot}/"，
        // 否则字符串插值会产生 "{archiveRoot}//"（双斜杠），匹配不到任何条目。
        var normalizedSkillPath = skillPath.TrimEnd('/');
        var prefix = string.IsNullOrEmpty(normalizedSkillPath)
            ? $"{archiveRoot}/"
            : $"{archiveRoot}/{normalizedSkillPath}/";
        var rootEntryFullName = string.IsNullOrEmpty(normalizedSkillPath)
            ? archiveRoot
            : $"{archiveRoot}/{normalizedSkillPath}";

        // 4. Filter entries that belong to this skill
        var skillEntries = zipArchive.Entries
            .Where(e => e.FullName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                        || e.FullName.Equals(rootEntryFullName, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (skillEntries.Count == 0)
            throw new InvalidOperationException($"Skill path '{skillPath}' not found in archive.");

        // 5. Safe extract (Zip Slip protection)
        var fullTargetRoot = Path.GetFullPath(targetDir);
        var installed = new List<string>();

        foreach (var entry in skillEntries)
        {
            // Compute relative path within the skill directory
            var relativePath = entry.FullName[prefix.Length..].TrimStart('/');

            // Skip the skill root directory entry itself
            if (string.IsNullOrEmpty(relativePath))
                continue;

            var destPath = Path.GetFullPath(Path.Combine(targetDir, relativePath));

            // Zip Slip check (normalize separators for comparison)
            var normalizedTarget = fullTargetRoot.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!destPath.StartsWith(normalizedTarget, StringComparison.OrdinalIgnoreCase)
                && !destPath.Equals(fullTargetRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    $"Zip Slip: entry '{entry.FullName}' -> '{destPath}' is outside '{fullTargetRoot}'.");

            if (entry.FullName.EndsWith('/'))
            {
                // Directory entry
                Directory.CreateDirectory(destPath);
                installed.Add(relativePath.TrimEnd('/') + "/");
            }
            else
            {
                // File entry
                Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
                using var entryStream = entry.Open();
                using var fileStream = new FileStream(destPath, FileMode.Create, FileAccess.Write);
                await entryStream.CopyToAsync(fileStream, ct);
                installed.Add(relativePath);
            }
        }

        return installed;
    }

    // ── Helpers ────────────────────────────────────────────────────

    private static string BuildSkillMd(SkillStoreInstallRequest req)
    {
        var content = req.Content ?? "";

        // Already has frontmatter — use as-is
        if (content.StartsWith("---"))
            return content;

        // Wrap with minimal frontmatter (no forced always:true)
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("---");
        sb.AppendLine($"name: {req.Name ?? req.Identifier}");
        sb.AppendLine($"description: {req.Description ?? ""}");
        if (!string.IsNullOrEmpty(req.Category))
        {
            sb.AppendLine($"tags: [\"{req.Category}\"]");
        }
        sb.AppendLine("---");
        sb.AppendLine();
        sb.Append(content);
        return sb.ToString();
    }

    private static string SanitizeDirectoryName(string identifier)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var result = string.Join("_", identifier.Split(invalid));
        result = result.Replace('/', '_').Replace('\\', '_').Replace("..", "_");
        return string.IsNullOrWhiteSpace(result) ? "unnamed-skill" : result;
    }

    private sealed record SkillStoreInstallRequest(
        string? Identifier,
        string? Name,
        string? Content,
        string? Description,
        string? Category,
        string? Version,
        string? Author,
        string? GithubSource);

    private sealed record EnabledPatchRequest(bool? Enabled);
}

public sealed class SkillStoreMeta
{
    public string Identifier { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Category { get; set; } = "";
    public string Version { get; set; } = "";
    public string Author { get; set; } = "";
    public string SourceUrl { get; set; } = "";
    public long InstalledAt { get; set; }
    // false 时 SkillLoader 跳过此 skill（仅对 store- 前缀目录生效）。
    // 默认 true：老 meta.json 没这字段，反序列化时拿默认值，视为启用，兼容历史数据。
    public bool Enabled { get; set; } = true;
}
