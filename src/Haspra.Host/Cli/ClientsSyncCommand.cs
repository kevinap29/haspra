using System.Text.Json;
using Haspra.Core.Common;
using Haspra.Host.Cli.ClientExporters;
using Haspra.Host.Services;

namespace Haspra.Host.Cli;

/// <summary>
/// Explicit opt-in CLI for detecting, syncing, and unsyncing Haspra's built-in SDLC pack
/// across 7 AI coding clients (<c>antigravity</c>, <c>claude</c>, <c>codex</c>, <c>cursor</c>,
/// <c>opencode</c>, <c>copilot</c>, <c>standard</c>) with SHA-256 ownership tracking.
/// </summary>
public static class ClientsSyncCommand
{
    private static readonly JsonSerializerOptions WriteJsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private sealed class ParsedArgs
    {
        public string? Subcommand { get; set; }
        public bool ShowHelp { get; set; }
        public bool DryRun { get; set; }
        public bool Force { get; set; }
        public bool WithMcpConfig { get; set; }
        public bool NoHooks { get; set; }
        public bool Json { get; set; }
        public string? TargetsRaw { get; set; }
        public string? ProjectDir { get; set; }
        public int McpPort { get; set; } = 5100;
    }

    public static async Task<int> ExecuteAsync(
        string[] args,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken ct = default,
        string? homeDirOverride = null,
        string? projectDirOverride = null,
        string? haspraExeOverride = null,
        IEmbeddedSdlcPackProvider? packOverride = null)
    {
        if (!TryParseArgs(args, out var parsed, out var parseError))
        {
            stderr.WriteLine(parseError);
            WriteUsage(stderr);
            return 1;
        }

        if (parsed.ShowHelp || string.IsNullOrWhiteSpace(parsed.Subcommand))
        {
            WriteUsage(stdout);
            return 0;
        }

        var homeDir = !string.IsNullOrWhiteSpace(homeDirOverride)
            ? Path.GetFullPath(homeDirOverride)
            : ResolveHomeDirectory();
        var projectDir = !string.IsNullOrWhiteSpace(parsed.ProjectDir)
            ? Path.GetFullPath(parsed.ProjectDir)
            : !string.IsNullOrWhiteSpace(projectDirOverride)
                ? Path.GetFullPath(projectDirOverride)
                : Directory.GetCurrentDirectory();

        var subcmd = parsed.Subcommand.ToLowerInvariant();
        if (subcmd == "detect")
        {
            var detected = ClientExporterEngine.DetectClients(homeDir, projectDir);
            if (parsed.Json)
            {
                stdout.WriteLine(JsonSerializer.Serialize(new
                {
                    homeDirectory = homeDir,
                    projectDirectory = projectDir,
                    clients = detected
                }, WriteJsonOptions));
                return 0;
            }

            stdout.WriteLine($"Detected AI coding clients (home: {homeDir}, project: {projectDir}):");
            foreach (var c in detected)
            {
                var status = c.Detected ? "FOUND" : "absent";
                var managed = c.HasManagedManifest ? $"managed: {c.ManagedFileCount} file(s)" : "unmanaged";
                stdout.WriteLine($"  - {c.Target,-12} [{status,-6}] ({c.Scope,-7}, {managed}) -> {c.TargetDirectory}");
            }

            return 0;
        }

        if (subcmd is not ("sync" or "unsync"))
        {
            stderr.WriteLine($"Unknown subcommand for 'clients': '{parsed.Subcommand}'. Expected detect, sync, or unsync.");
            WriteUsage(stderr);
            return 1;
        }

        if (!TryResolveSelectedTargets(parsed.TargetsRaw, homeDir, projectDir, out var selectedTargets, out var targetError))
        {
            stderr.WriteLine(targetError);
            return 1;
        }

        if (selectedTargets.Count == 0)
        {
            stdout.WriteLine("No matching detected client directories found. Pass --targets <list|all> to target specific clients.");
            return 0;
        }

        var pack = packOverride ?? new EmbeddedSdlcPackProvider();
        var haspraExe = !string.IsNullOrWhiteSpace(haspraExeOverride)
            ? haspraExeOverride
            : ResolveHaspraExecutablePath();

        var outcomes = new List<TargetSyncOutcome>(selectedTargets.Count);
        foreach (var target in selectedTargets)
        {
            var targetDir = ClientExporterEngine.ResolveTargetRootDirectory(target, homeDir, projectDir);
            TargetSyncOutcome outcome;

            if (subcmd == "sync")
            {
                var planned = ClientExporterEngine.BuildPlannedFiles(
                    target,
                    pack,
                    haspraExe,
                    includeHooks: !parsed.NoHooks);

                outcome = await ManagedSyncManifestStore.ApplySyncAsync(
                    target,
                    targetDir,
                    pack.PackVersion,
                    planned,
                    dryRun: parsed.DryRun,
                    force: parsed.Force,
                    ct).ConfigureAwait(false);

                if (parsed.WithMcpConfig && string.Equals(target, "antigravity", StringComparison.OrdinalIgnoreCase))
                {
                    var mcpConfigPath = Path.Combine(targetDir, "antigravity", "mcp_config.json");
                    var mergeResult = await ManagedSyncManifestStore.MergeMcpConfigEntryAsync(
                        mcpConfigPath,
                        "antigravity/mcp_config.json",
                        parsed.McpPort,
                        parsed.DryRun,
                        ct).ConfigureAwait(false);
                    var mergedActions = outcome.Actions.Concat([mergeResult]).ToList();
                    outcome = outcome with { Actions = mergedActions };
                }
            }
            else
            {
                outcome = await ManagedSyncManifestStore.ApplyUnsyncAsync(
                    target,
                    targetDir,
                    dryRun: parsed.DryRun,
                    force: parsed.Force,
                    ct).ConfigureAwait(false);

                if (parsed.WithMcpConfig && string.Equals(target, "antigravity", StringComparison.OrdinalIgnoreCase))
                {
                    var mcpConfigPath = Path.Combine(targetDir, "antigravity", "mcp_config.json");
                    var removeResult = await ManagedSyncManifestStore.RemoveMcpConfigEntryAsync(
                        mcpConfigPath,
                        "antigravity/mcp_config.json",
                        parsed.DryRun,
                        ct).ConfigureAwait(false);
                    var mergedActions = outcome.Actions.Concat([removeResult]).ToList();
                    outcome = outcome with { Actions = mergedActions };
                }
            }

            outcomes.Add(outcome);
        }

        if (parsed.Json)
        {
            stdout.WriteLine(JsonSerializer.Serialize(new
            {
                operation = subcmd,
                dryRun = parsed.DryRun,
                force = parsed.Force,
                outcomes
            }, WriteJsonOptions));
            return 0;
        }

        var modeBanner = parsed.DryRun ? " [DRY-RUN]" : string.Empty;
        stdout.WriteLine($"Haspra clients {subcmd}{modeBanner}:");
        foreach (var o in outcomes)
        {
            var created = o.Actions.Count(a => a.Action is "CREATE" or "MERGE_CREATE");
            var updated = o.Actions.Count(a => a.Action is "UPDATE" or "MERGE_UPDATE");
            var deleted = o.Actions.Count(a => a.Action is "DELETE" or "MERGE_REMOVE");
            var skipped = o.Actions.Count(a => a.Action == "SKIP");
            var unchanged = o.Actions.Count(a => a.Action == "UNCHANGED");

            stdout.WriteLine($"  [{o.Target}] {o.RootDirectory}");
            stdout.WriteLine($"    Summary: create={created}, update={updated}, delete={deleted}, unchanged={unchanged}, skip={skipped}");
            foreach (var a in o.Actions.Where(x => x.Action != "UNCHANGED"))
            {
                var note = string.IsNullOrWhiteSpace(a.Note) ? string.Empty : $" ({a.Note})";
                stdout.WriteLine($"    - {a.Action,-12} {a.RelativePath}{note}");
            }
            foreach (var w in o.Warnings)
            {
                stdout.WriteLine($"    ! WARN: {w}");
            }
        }

        return 0;
    }

    private static bool TryResolveSelectedTargets(
        string? rawTargets,
        string homeDir,
        string projectDir,
        out List<string> targets,
        out string error)
    {
        targets = [];
        error = string.Empty;

        var raw = string.IsNullOrWhiteSpace(rawTargets) ? "detected" : rawTargets.Trim();
        if (string.Equals(raw, "all", StringComparison.OrdinalIgnoreCase))
        {
            targets.AddRange(ClientExporterEngine.AllTargets);
            return true;
        }

        if (string.Equals(raw, "detected", StringComparison.OrdinalIgnoreCase))
        {
            var detected = ClientExporterEngine.DetectClients(homeDir, projectDir);
            targets.AddRange(detected.Where(d => d.Detected || d.HasManagedManifest).Select(d => d.Target));
            return true;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!ClientExporterEngine.IsValidTarget(part))
            {
                error = $"Unknown client target '{part}'. Supported targets: {string.Join(", ", ClientExporterEngine.AllTargets)}, detected, all.";
                return false;
            }

            var normalized = part.ToLowerInvariant();
            if (seen.Add(normalized))
            {
                targets.Add(normalized);
            }
        }

        if (targets.Count == 0)
        {
            error = $"No valid client targets specified. Supported targets: {string.Join(", ", ClientExporterEngine.AllTargets)}, detected, all.";
            return false;
        }

        return true;
    }

    private static bool TryParseArgs(string[] args, out ParsedArgs parsed, out string error)
    {
        parsed = new ParsedArgs();
        error = string.Empty;

        var startIndex = args.Length > 0 && string.Equals(args[0].Trim(), "clients", StringComparison.OrdinalIgnoreCase)
            ? 1
            : 0;

        for (var i = startIndex; i < args.Length; i++)
        {
            var arg = args[i].Trim();
            if (arg is "--help" or "-h" or "help")
            {
                parsed.ShowHelp = true;
                return true;
            }

            if (parsed.Subcommand is null && !arg.StartsWith('-'))
            {
                parsed.Subcommand = arg;
                continue;
            }

            if (string.Equals(arg, "--dry-run", StringComparison.OrdinalIgnoreCase))
            {
                parsed.DryRun = true;
                continue;
            }

            if (string.Equals(arg, "--force", StringComparison.OrdinalIgnoreCase))
            {
                parsed.Force = true;
                continue;
            }

            if (string.Equals(arg, "--with-mcp-config", StringComparison.OrdinalIgnoreCase))
            {
                parsed.WithMcpConfig = true;
                continue;
            }

            if (string.Equals(arg, "--no-hooks", StringComparison.OrdinalIgnoreCase))
            {
                parsed.NoHooks = true;
                continue;
            }

            if (string.Equals(arg, "--json", StringComparison.OrdinalIgnoreCase))
            {
                parsed.Json = true;
                continue;
            }

            if (string.Equals(arg, "--targets", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= args.Length)
                {
                    error = "Missing value for --targets.";
                    return false;
                }

                parsed.TargetsRaw = args[++i].Trim();
                continue;
            }

            if (arg.StartsWith("--targets=", StringComparison.OrdinalIgnoreCase))
            {
                parsed.TargetsRaw = arg["--targets=".Length..].Trim();
                continue;
            }

            if (string.Equals(arg, "--project-dir", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= args.Length)
                {
                    error = "Missing value for --project-dir.";
                    return false;
                }

                parsed.ProjectDir = args[++i].Trim();
                continue;
            }

            if (arg.StartsWith("--project-dir=", StringComparison.OrdinalIgnoreCase))
            {
                parsed.ProjectDir = arg["--project-dir=".Length..].Trim();
                continue;
            }

            if (string.Equals(arg, "--mcp-port", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                if (!int.TryParse(args[++i].Trim(), out var port) || port < 1 || port > 65535)
                {
                    error = "Invalid --mcp-port value (expected 1..65535).";
                    return false;
                }

                parsed.McpPort = port;
                continue;
            }

            error = $"Unknown option for 'clients': '{arg}'.";
            return false;
        }

        return true;
    }

    private static string ResolveHomeDirectory()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(home))
        {
            return home;
        }

        return Environment.GetEnvironmentVariable("HOME")
               ?? Environment.GetEnvironmentVariable("USERPROFILE")
               ?? Directory.GetCurrentDirectory();
    }

    private static string ResolveHaspraExecutablePath()
    {
        var processPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(processPath) &&
            Path.GetFileNameWithoutExtension(processPath).Equals("haspra", StringComparison.OrdinalIgnoreCase))
        {
            return processPath;
        }

        return "haspra";
    }

    public static void WriteUsage(TextWriter writer)
    {
        writer.WriteLine("Usage: haspra clients <detect|sync|unsync> [options]");
        writer.WriteLine("Subcommands:");
        writer.WriteLine("  detect                 Inspect installed AI coding client directories and managed packs");
        writer.WriteLine("  sync                   Sync Haspra built-in SDLC agents/rules/skills to selected clients (opt-in)");
        writer.WriteLine("  unsync                 Remove only Haspra-managed files tracked in .haspra-managed.json");
        writer.WriteLine("Options:");
        writer.WriteLine($"  --targets <list>       Comma-separated targets ({string.Join(", ", ClientExporterEngine.AllTargets)}), 'detected' (default), or 'all'");
        writer.WriteLine("  --project-dir <path>   Target repository root for project-scoped clients (cursor, copilot, standard)");
        writer.WriteLine("  --dry-run              Preview planned CREATE/UPDATE/SKIP/DELETE actions without writing disk");
        writer.WriteLine("  --force                Overwrite user-owned or user-modified files (never overrides director-agent non-collision paths)");
        writer.WriteLine("  --with-mcp-config      Safely merge/remove only mcpServers.haspra in Antigravity mcp_config.json");
        writer.WriteLine("  --no-hooks             Skip writing Antigravity PreToolUse hooks.json ('haspra guardrail-check')");
        writer.WriteLine("  --json                 Output machine-readable JSON");
    }
}
