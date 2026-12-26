using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Haspra.Core.Common;

namespace Haspra.Host.Cli.ClientExporters;

public sealed record ManagedSyncFileEntry(
    string RelativePath,
    string Sha256);

public sealed record ManagedSyncManifest(
    int SchemaVersion,
    string Target,
    string PackVersion,
    string UpdatedUtc,
    IReadOnlyList<ManagedSyncFileEntry> Files);

public sealed record PlannedFileWrite(
    string RelativePath,
    string Content);

public sealed record SyncFileActionResult(
    string RelativePath,
    string Action,
    string? Note = null);

public sealed record TargetSyncOutcome(
    string Target,
    string RootDirectory,
    bool DryRun,
    IReadOnlyList<SyncFileActionResult> Actions,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Manages per-target ownership tracking (<c>.haspra-managed.json</c> + SHA-256 verification),
/// conflict protection for user-owned or user-modified files, safe JSON merging for shared
/// <c>mcp_config.json</c>, and strict non-collision boundaries (including <c>director-agent</c>).
/// </summary>
public static class ManagedSyncManifestStore
{
    public const string ManifestFileName = ".haspra-managed.json";
    private const int CurrentSchemaVersion = 1;

    private static readonly JsonSerializerOptions ReadJsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly JsonSerializerOptions WriteJsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private static readonly JsonDocumentOptions LenientJsonDocOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    /// <summary>
    /// Strict Non-Collision Guard: files and prefixes owned by <c>director-custom-agent-antigravity</c>
    /// that Haspra MUST NEVER create, overwrite, or delete — even when <c>--force</c> is supplied.
    /// </summary>
    private static readonly HashSet<string> DirectorReservedAgentFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "video-director.md",
        "audio-timing.md",
        "scene-svelte-three.md",
        "video-qa-render.md",
        "asset-3d-blender.md"
    };

    public static bool IsProtectedNonCollisionPath(string target, string relativePath)
    {
        if (!string.Equals(target, "antigravity", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var norm = NormalizeRelativePath(relativePath);
        if (norm.Length == 0)
        {
            return true;
        }

        if (string.Equals(norm, ".director-addons.json", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(norm, ".director-keys.env", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(norm, "config/plugins/antigravity-video-director", StringComparison.OrdinalIgnoreCase) ||
            norm.StartsWith("config/plugins/antigravity-video-director/", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var fileName = Path.GetFileName(norm);
        if (DirectorReservedAgentFiles.Contains(fileName) &&
            (norm.StartsWith("agents/", StringComparison.OrdinalIgnoreCase) ||
             norm.StartsWith("config/agents/", StringComparison.OrdinalIgnoreCase) ||
             norm.StartsWith("antigravity/agents/", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return false;
    }

    public static string NormalizeRelativePath(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return string.Empty;
        }

        return relativePath.Replace('\\', '/').Trim().TrimStart('/');
    }

    public static string ComputeSha256Hex(string content)
    {
        var bytes = Encoding.UTF8.GetBytes(content);
        var hash = SHA256.HashData(bytes);
        return Convert.ToHexStringLower(hash);
    }

    public static string ComputeFileSha256Hex(string fullPath)
    {
        using var stream = File.OpenRead(fullPath);
        var hash = SHA256.HashData(stream);
        return Convert.ToHexStringLower(hash);
    }

    public static ManagedSyncManifest? LoadManifest(string targetRootDir)
    {
        var manifestPath = Path.Combine(targetRootDir, ManifestFileName);
        if (!File.Exists(manifestPath))
        {
            return null;
        }

        try
        {
            var raw = File.ReadAllText(manifestPath, Encoding.UTF8);
            return JsonSerializer.Deserialize<ManagedSyncManifest>(raw, ReadJsonOptions);
        }
        catch
        {
            return null;
        }
    }

    public static async Task<TargetSyncOutcome> ApplySyncAsync(
        string target,
        string targetRootDir,
        string packVersion,
        IReadOnlyList<PlannedFileWrite> plannedFiles,
        bool dryRun,
        bool force,
        CancellationToken ct = default)
    {
        var fullRoot = Path.GetFullPath(targetRootDir);
        var existingManifest = LoadManifest(fullRoot);
        var existingByPath = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (existingManifest?.Files is not null)
        {
            foreach (var entry in existingManifest.Files)
            {
                var norm = NormalizeRelativePath(entry.RelativePath);
                if (norm.Length > 0)
                {
                    existingByPath[norm] = entry.Sha256;
                }
            }
        }

        var actions = new List<SyncFileActionResult>();
        var warnings = new List<string>();
        var nextManaged = new Dictionary<string, string>(existingByPath, StringComparer.OrdinalIgnoreCase);

        foreach (var file in plannedFiles)
        {
            var rel = NormalizeRelativePath(file.RelativePath);
            if (rel.Length == 0 || rel.Contains("..", StringComparison.Ordinal))
            {
                warnings.Add($"Rejected unsafe relative path '{file.RelativePath}'.");
                continue;
            }

            if (IsProtectedNonCollisionPath(target, rel))
            {
                actions.Add(new SyncFileActionResult(rel, "SKIP", "protected non-collision path (director-agent)"));
                warnings.Add($"Blocked write to protected non-collision path '{rel}'.");
                continue;
            }

            var fullPath = Path.GetFullPath(Path.Combine(fullRoot, rel.Replace('/', Path.DirectorySeparatorChar)));
            if (!IsContainedWithin(fullRoot, fullPath))
            {
                warnings.Add($"Rejected path escaping target root: '{rel}'.");
                continue;
            }

            var desiredHash = ComputeSha256Hex(file.Content);
            var exists = File.Exists(fullPath);
            var wasManaged = existingByPath.TryGetValue(rel, out var recordedHash);

            if (!exists)
            {
                actions.Add(new SyncFileActionResult(rel, "CREATE"));
                if (!dryRun)
                {
                    await AtomicFileWriter.WriteTextAtomicAsync(fullPath, file.Content, restrictUnixPermissions: false, ct).ConfigureAwait(false);
                }

                nextManaged[rel] = desiredHash;
                continue;
            }

            var currentHash = ComputeFileSha256Hex(fullPath);

            if (!wasManaged)
            {
                if (!force)
                {
                    actions.Add(new SyncFileActionResult(rel, "SKIP", "user-owned file exists (pass --force to overwrite)"));
                    warnings.Add($"Skipped user-owned file '{rel}' in {target} (not tracked in {ManifestFileName}).");
                    continue;
                }

                actions.Add(new SyncFileActionResult(rel, "UPDATE", "overwritten via --force"));
                if (!dryRun)
                {
                    await AtomicFileWriter.WriteTextAtomicAsync(fullPath, file.Content, restrictUnixPermissions: false, ct).ConfigureAwait(false);
                }

                nextManaged[rel] = desiredHash;
                continue;
            }

            if (string.Equals(currentHash, desiredHash, StringComparison.OrdinalIgnoreCase))
            {
                actions.Add(new SyncFileActionResult(rel, "UNCHANGED"));
                nextManaged[rel] = desiredHash;
                continue;
            }

            if (!string.Equals(currentHash, recordedHash, StringComparison.OrdinalIgnoreCase) && !force)
            {
                actions.Add(new SyncFileActionResult(rel, "SKIP", "user-modified managed file (pass --force to overwrite)"));
                warnings.Add($"Skipped user-modified file '{rel}' in {target} (hash mismatch against {ManifestFileName}).");
                continue;
            }

            actions.Add(new SyncFileActionResult(rel, "UPDATE", !string.Equals(currentHash, recordedHash, StringComparison.OrdinalIgnoreCase) ? "overwritten via --force" : null));
            if (!dryRun)
            {
                await AtomicFileWriter.WriteTextAtomicAsync(fullPath, file.Content, restrictUnixPermissions: false, ct).ConfigureAwait(false);
            }

            nextManaged[rel] = desiredHash;
        }

        if (!dryRun && nextManaged.Count > 0)
        {
            var manifest = new ManagedSyncManifest(
                SchemaVersion: CurrentSchemaVersion,
                Target: target,
                PackVersion: packVersion,
                UpdatedUtc: DateTime.UtcNow.ToString("O"),
                Files: nextManaged
                    .OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(k => new ManagedSyncFileEntry(k.Key, k.Value))
                    .ToList());

            var manifestPath = Path.Combine(fullRoot, ManifestFileName);
            var json = JsonSerializer.Serialize(manifest, WriteJsonOptions);
            await AtomicFileWriter.WriteTextAtomicAsync(manifestPath, json, restrictUnixPermissions: false, ct).ConfigureAwait(false);
        }

        return new TargetSyncOutcome(target, fullRoot, dryRun, actions, warnings);
    }

    public static async Task<TargetSyncOutcome> ApplyUnsyncAsync(
        string target,
        string targetRootDir,
        bool dryRun,
        bool force,
        CancellationToken ct = default)
    {
        var fullRoot = Path.GetFullPath(targetRootDir);
        var manifest = LoadManifest(fullRoot);
        var actions = new List<SyncFileActionResult>();
        var warnings = new List<string>();

        if (manifest is null || manifest.Files is null || manifest.Files.Count == 0)
        {
            return new TargetSyncOutcome(target, fullRoot, dryRun, actions, warnings);
        }

        var remaining = new List<ManagedSyncFileEntry>();
        foreach (var entry in manifest.Files)
        {
            var rel = NormalizeRelativePath(entry.RelativePath);
            if (rel.Length == 0 || rel.Contains("..", StringComparison.Ordinal) || IsProtectedNonCollisionPath(target, rel))
            {
                continue;
            }

            var fullPath = Path.GetFullPath(Path.Combine(fullRoot, rel.Replace('/', Path.DirectorySeparatorChar)));
            if (!IsContainedWithin(fullRoot, fullPath))
            {
                continue;
            }

            if (!File.Exists(fullPath))
            {
                actions.Add(new SyncFileActionResult(rel, "ALREADY_ABSENT"));
                continue;
            }

            var currentHash = ComputeFileSha256Hex(fullPath);
            if (!string.Equals(currentHash, entry.Sha256, StringComparison.OrdinalIgnoreCase) && !force)
            {
                actions.Add(new SyncFileActionResult(rel, "SKIP", "user-modified managed file preserved (pass --force to delete)"));
                warnings.Add($"Preserved user-modified file '{rel}' during unsync.");
                remaining.Add(entry);
                continue;
            }

            actions.Add(new SyncFileActionResult(rel, "DELETE"));
            if (!dryRun)
            {
                File.Delete(fullPath);
                TryPruneEmptyParents(Path.GetDirectoryName(fullPath), fullRoot);
            }
        }

        if (!dryRun)
        {
            var manifestPath = Path.Combine(fullRoot, ManifestFileName);
            if (remaining.Count == 0)
            {
                if (File.Exists(manifestPath))
                {
                    File.Delete(manifestPath);
                }
            }
            else
            {
                var updated = manifest with
                {
                    UpdatedUtc = DateTime.UtcNow.ToString("O"),
                    Files = remaining
                };
                await AtomicFileWriter.WriteTextAtomicAsync(
                    manifestPath,
                    JsonSerializer.Serialize(updated, WriteJsonOptions),
                    restrictUnixPermissions: false,
                    ct).ConfigureAwait(false);
            }
        }

        return new TargetSyncOutcome(target, fullRoot, dryRun, actions, warnings);
    }

    /// <summary>
    /// Safely merges ONLY the <c>mcpServers.haspra</c> entry into a client <c>mcp_config.json</c>
    /// without touching any other configured MCP servers (e.g., <c>vaultra</c>, <c>context7</c>).
    /// </summary>
    public static async Task<SyncFileActionResult> MergeMcpConfigEntryAsync(
        string mcpConfigFullPath,
        string displayRelativePath,
        int mcpPort,
        bool dryRun,
        CancellationToken ct = default)
    {
        JsonObject rootObj;
        if (File.Exists(mcpConfigFullPath))
        {
            var raw = await File.ReadAllTextAsync(mcpConfigFullPath, ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(raw))
            {
                try
                {
                    if (JsonNode.Parse(raw, documentOptions: LenientJsonDocOptions) is JsonObject parsed)
                    {
                        rootObj = parsed;
                    }
                    else
                    {
                        return new SyncFileActionResult(displayRelativePath, "SKIP", "existing mcp_config.json root is not a JSON object");
                    }
                }
                catch
                {
                    return new SyncFileActionResult(displayRelativePath, "SKIP", "existing mcp_config.json could not be parsed as valid JSON");
                }
            }
            else
            {
                rootObj = new JsonObject();
            }
        }
        else
        {
            rootObj = new JsonObject();
        }

        if (rootObj["mcpServers"] is not JsonObject serversObj)
        {
            serversObj = new JsonObject();
            rootObj["mcpServers"] = serversObj;
        }

        var existed = serversObj.ContainsKey("haspra");
        serversObj["haspra"] = new JsonObject
        {
            ["serverUrl"] = $"http://127.0.0.1:{mcpPort}/mcp",
            ["headers"] = new JsonObject
            {
                ["Authorization"] = "Bearer ${HASPRA_PAT}"
            }
        };

        if (!dryRun)
        {
            await AtomicFileWriter.WriteTextAtomicAsync(
                mcpConfigFullPath,
                rootObj.ToJsonString(WriteJsonOptions),
                restrictUnixPermissions: true,
                ct).ConfigureAwait(false);
        }

        return new SyncFileActionResult(
            displayRelativePath,
            existed ? "MERGE_UPDATE" : "MERGE_CREATE",
            "updated mcpServers.haspra only (preserved other MCP servers)");
    }

    public static async Task<SyncFileActionResult> RemoveMcpConfigEntryAsync(
        string mcpConfigFullPath,
        string displayRelativePath,
        bool dryRun,
        CancellationToken ct = default)
    {
        if (!File.Exists(mcpConfigFullPath))
        {
            return new SyncFileActionResult(displayRelativePath, "ALREADY_ABSENT");
        }

        try
        {
            var raw = await File.ReadAllTextAsync(mcpConfigFullPath, ct).ConfigureAwait(false);
            if (JsonNode.Parse(raw, documentOptions: LenientJsonDocOptions) is not JsonObject rootObj ||
                rootObj["mcpServers"] is not JsonObject serversObj ||
                !serversObj.ContainsKey("haspra"))
            {
                return new SyncFileActionResult(displayRelativePath, "UNCHANGED", "mcpServers.haspra not present");
            }

            serversObj.Remove("haspra");
            if (!dryRun)
            {
                await AtomicFileWriter.WriteTextAtomicAsync(
                    mcpConfigFullPath,
                    rootObj.ToJsonString(WriteJsonOptions),
                    restrictUnixPermissions: true,
                    ct).ConfigureAwait(false);
            }

            return new SyncFileActionResult(displayRelativePath, "MERGE_REMOVE", "removed mcpServers.haspra only");
        }
        catch
        {
            return new SyncFileActionResult(displayRelativePath, "SKIP", "existing mcp_config.json could not be parsed");
        }
    }

    private static bool IsContainedWithin(string rootDir, string candidateFullPath)
    {
        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        var rootWithSep = rootDir.EndsWith(Path.DirectorySeparatorChar)
            ? rootDir
            : rootDir + Path.DirectorySeparatorChar;
        return candidateFullPath.StartsWith(rootWithSep, comparison);
    }

    private static void TryPruneEmptyParents(string? dir, string stopAtRoot)
    {
        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        var fullStop = Path.GetFullPath(stopAtRoot);

        while (!string.IsNullOrEmpty(dir))
        {
            var fullDir = Path.GetFullPath(dir);
            if (string.Equals(fullDir, fullStop, comparison) || !IsContainedWithin(fullStop, fullDir))
            {
                break;
            }

            try
            {
                if (Directory.EnumerateFileSystemEntries(fullDir).Any())
                {
                    break;
                }

                Directory.Delete(fullDir);
                dir = Path.GetDirectoryName(fullDir);
            }
            catch
            {
                break;
            }
        }
    }
}
