using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Haspra.Core.Common;
using Haspra.Core.Data;
using Haspra.Host.Cli.ClientExporters;
using Haspra.Host.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Haspra.Host.Cli;

public sealed record DoctorCheckItem(
    string Id,
    string Category,
    string Status,
    string Message,
    string? Hint = null);

public sealed record DoctorReportDto(
    string Status,
    int ExitCode,
    string Version,
    string Rid,
    IReadOnlyList<DoctorCheckItem> Checks);

/// <summary>
/// Cross-OS non-destructive self-diagnostic command (<c>haspra doctor [--json]</c>).
/// Exit codes: <c>0</c> = healthy, <c>1</c> = critical error(s), <c>2</c> = warning(s) only.
/// </summary>
public static class DoctorCommand
{
    private static readonly JsonSerializerOptions WriteJsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    public static async Task<int> ExecuteAsync(
        string[] args,
        IHaspraPathProvider pathProvider,
        IWorkspacePathGuard pathGuard,
        IOptions<HaspraOptions> options,
        IGitContextService? gitContextService = null,
        IDbContextFactory<HaspraDbContext>? dbContextFactory = null,
        IEmbeddedSdlcPackProvider? embeddedSdlcPack = null,
        TextWriter? stdout = null,
        TextWriter? stderr = null,
        CancellationToken ct = default,
        Func<int, CancellationToken, Task<bool>>? portListeningProbe = null,
        Func<bool>? ripgrepAvailableProbe = null,
        Func<CancellationToken, Task<bool>>? nodeAvailableProbe = null,
        string? homeDirOverride = null,
        string? projectDirOverride = null)
    {
        var outWriter = stdout ?? Console.Out;
        var errWriter = stderr ?? Console.Error;

        var jsonOutput = false;
        var showHelp = false;

        var startIndex = args.Length > 0 && string.Equals(args[0].Trim(), "doctor", StringComparison.OrdinalIgnoreCase)
            ? 1
            : 0;

        for (var i = startIndex; i < args.Length; i++)
        {
            var arg = args[i].Trim();
            if (arg is "--help" or "-h" or "help")
            {
                showHelp = true;
                break;
            }

            if (string.Equals(arg, "--json", StringComparison.OrdinalIgnoreCase))
            {
                jsonOutput = true;
                continue;
            }

            errWriter.WriteLine($"Unknown option for 'doctor': '{arg}'.");
            WriteUsage(errWriter);
            return 1;
        }

        if (showHelp)
        {
            WriteUsage(outWriter);
            return 0;
        }

        var checks = new List<DoctorCheckItem>();
        var portProbe = portListeningProbe ?? DefaultProbeLoopbackPortAsync;
        var rgProbe = ripgrepAvailableProbe ?? DefaultIsRipgrepAvailable;
        var nodeProbe = nodeAvailableProbe ?? (token => NodeRuntimeProbe.IsNodeAvailableAsync(token, timeoutSeconds: 3));

        // 1. Configuration validation
        HaspraOptions? opts = null;
        try
        {
            opts = options.Value;
        }
        catch (OptionsValidationException ex)
        {
            checks.Add(new DoctorCheckItem(
                "config.options",
                "config",
                "ERROR",
                $"Configuration failed validation: {string.Join("; ", ex.Failures)}",
                "Fix config.json or run 'haspra setup'."));
        }

        if (opts is not null)
        {
            var configExists = File.Exists(pathProvider.ConfigFilePath);
            var valResult = new HaspraOptionsValidator().Validate(null, opts);
            if (valResult.Failed && valResult.Failures is not null)
            {
                checks.Add(new DoctorCheckItem(
                    "config.validation",
                    "config",
                    "ERROR",
                    $"Invalid config.json: {string.Join("; ", valResult.Failures)}",
                    $"Inspect {pathProvider.ConfigFilePath} or run 'haspra setup'."));
            }
            else if (!configExists)
            {
                checks.Add(new DoctorCheckItem(
                    "config.file",
                    "config",
                    "WARN",
                    $"config.json not found at {pathProvider.ConfigFilePath} (using in-memory defaults).",
                    "Run 'haspra init' or 'haspra setup' to persist configuration."));
            }
            else
            {
                checks.Add(new DoctorCheckItem(
                    "config.validation",
                    "config",
                    "OK",
                    $"config.json valid ({pathProvider.ConfigFilePath})."));
            }
        }

        // 2. Secrets store presence & OS permission check
        CheckSecretsStore(pathProvider.SecretsFilePath, checks);

        // 3. SQLite WAL & schema version check
        await CheckSqliteDatabaseAsync(pathProvider.DatabaseFilePath, checks, ct).ConfigureAwait(false);

        // 4. Loopback ports (:5100 MCP & :5101 Admin)
        var mcpPort = opts?.McpPort ?? 5100;
        var adminPort = opts?.AdminPort ?? 5101;
        var mcpListening = await portProbe(mcpPort, ct).ConfigureAwait(false);
        var adminListening = await portProbe(adminPort, ct).ConfigureAwait(false);

        if (mcpListening && adminListening)
        {
            checks.Add(new DoctorCheckItem(
                "daemon.ports",
                "runtime",
                "OK",
                $"Haspra daemon listening on 127.0.0.1:{mcpPort} (MCP) and 127.0.0.1:{adminPort} (Admin UI)."));
        }
        else if (!mcpListening && !adminListening)
        {
            checks.Add(new DoctorCheckItem(
                "daemon.ports",
                "runtime",
                "WARN",
                $"No listener detected on 127.0.0.1:{mcpPort} or 127.0.0.1:{adminPort} (daemon not running).",
                "Start with 'haspra' or 'haspra service install' (or use 'haspra --stdio' for local stdio MCP)."));
        }
        else
        {
            checks.Add(new DoctorCheckItem(
                "daemon.ports",
                "runtime",
                "ERROR",
                $"Partial port state: :{mcpPort}={(mcpListening ? "listening" : "closed")}, :{adminPort}={(adminListening ? "listening" : "closed")}.",
                "Check for port conflicts or restart the Haspra background service ('haspra service restart')."));
        }

        // 5. Ripgrep (rg) availability
        if (rgProbe())
        {
            checks.Add(new DoctorCheckItem(
                "tools.ripgrep",
                "runtime",
                "OK",
                "ripgrep ('rg') found on PATH (fast batch_search enabled)."));
        }
        else
        {
            checks.Add(new DoctorCheckItem(
                "tools.ripgrep",
                "runtime",
                "WARN",
                "ripgrep ('rg') not found on PATH; batch_search will use managed C# fallback.",
                "Install ripgrep for faster large-workspace code search."));
        }

        // 6. SDLC Pack & Option 1A Migration Hint
        await CheckSdlcPackAsync(opts, embeddedSdlcPack, nodeProbe, checks, ct).ConfigureAwait(false);

        // 7. Workspaces & Protected Branch Check
        await CheckWorkspacesAsync(opts, pathGuard, gitContextService, dbContextFactory, checks, ct).ConfigureAwait(false);

        // 8. Detected Local IDE Clients
        var homeDir = !string.IsNullOrWhiteSpace(homeDirOverride)
            ? Path.GetFullPath(homeDirOverride)
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var projectDir = !string.IsNullOrWhiteSpace(projectDirOverride)
            ? Path.GetFullPath(projectDirOverride)
            : Directory.GetCurrentDirectory();
        if (!string.IsNullOrWhiteSpace(homeDir))
        {
            var detectedClients = ClientExporterEngine.DetectClients(homeDir, projectDir);
            var foundNames = detectedClients.Where(c => c.Detected).Select(c => c.Target).ToList();
            var managedNames = detectedClients.Where(c => c.HasManagedManifest).Select(c => c.Target).ToList();

            checks.Add(new DoctorCheckItem(
                "clients.detected",
                "clients",
                "OK",
                foundNames.Count > 0
                    ? $"Detected IDE/agent clients: {string.Join(", ", foundNames)} (managed sync: {(managedNames.Count > 0 ? string.Join(", ", managedNames) : "none")})."
                    : "No local IDE client directories detected.",
                foundNames.Count > 0 && managedNames.Count == 0
                    ? "Optionally sync built-in SDLC agents/skills with: haspra clients sync --targets detected --dry-run"
                    : null));
        }

        var errorCount = checks.Count(c => string.Equals(c.Status, "ERROR", StringComparison.Ordinal));
        var warnCount = checks.Count(c => string.Equals(c.Status, "WARN", StringComparison.Ordinal));
        var exitCode = errorCount > 0 ? 1 : warnCount > 0 ? 2 : 0;
        var overallStatus = errorCount > 0 ? "ERROR" : warnCount > 0 ? "WARN" : "OK";

        var report = new DoctorReportDto(
            Status: overallStatus,
            ExitCode: exitCode,
            Version: HaspraVersion.DisplayVersion,
            Rid: SelfUpdateCommand.GetCurrentRid(),
            Checks: checks);

        if (jsonOutput)
        {
            outWriter.WriteLine(JsonSerializer.Serialize(report, WriteJsonOptions));
            return exitCode;
        }

        outWriter.WriteLine($"Haspra Doctor {report.Version} ({report.Rid})");
        outWriter.WriteLine("============================================================");
        foreach (var check in checks)
        {
            outWriter.WriteLine($"[{check.Status,-5}] {check.Id}: {check.Message}");
            if (!string.IsNullOrWhiteSpace(check.Hint))
            {
                outWriter.WriteLine($"        Hint: {check.Hint}");
            }
        }

        outWriter.WriteLine("============================================================");
        outWriter.WriteLine($"Overall: {overallStatus} ({checks.Count(c => c.Status == "OK")} OK, {warnCount} WARN, {errorCount} ERROR)");
        return exitCode;
    }

    private static void CheckSecretsStore(string secretsPath, List<DoctorCheckItem> checks)
    {
        if (!File.Exists(secretsPath))
        {
            checks.Add(new DoctorCheckItem(
                "security.secrets",
                "security",
                "WARN",
                $"Secrets store not initialized yet ({secretsPath}).",
                "Run 'haspra init' or 'haspra setup' to generate OAuth & PAT credentials."));
            return;
        }

        if (!OperatingSystem.IsWindows())
        {
            try
            {
                var mode = File.GetUnixFileMode(secretsPath);
                const UnixFileMode forbiddenMask =
                    UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
                    UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute |
                    UnixFileMode.UserExecute;

                if ((mode & forbiddenMask) != 0)
                {
                    checks.Add(new DoctorCheckItem(
                        "security.secrets",
                        "security",
                        "ERROR",
                        $"Insecure Unix permissions on {secretsPath} (mode: {Convert.ToString((int)mode, 8)} — expected 0600).",
                        $"Run: chmod 600 \"{secretsPath}\""));
                    return;
                }

                checks.Add(new DoctorCheckItem(
                    "security.secrets",
                    "security",
                    "OK",
                    $"Secrets store present with strict 0600 Unix permissions ({secretsPath})."));
                return;
            }
            catch (Exception ex)
            {
                checks.Add(new DoctorCheckItem(
                    "security.secrets",
                    "security",
                    "ERROR",
                    $"Unable to verify Unix permissions on secrets store ({ex.GetType().Name})."));
                return;
            }
        }

        checks.Add(new DoctorCheckItem(
            "security.secrets",
            "security",
            "OK",
            $"Secrets store present and protected via Windows DPAPI ({secretsPath})."));
    }

    private static async Task CheckSqliteDatabaseAsync(
        string databasePath,
        List<DoctorCheckItem> checks,
        CancellationToken ct)
    {
        if (!File.Exists(databasePath))
        {
            checks.Add(new DoctorCheckItem(
                "storage.sqlite",
                "storage",
                "WARN",
                $"SQLite database not initialized yet ({databasePath}).",
                "Will be initialized automatically on first daemon start."));
            return;
        }

        try
        {
            await using var conn = new SqliteConnection($"Data Source={databasePath};Mode=ReadOnly;Pooling=False");
            await conn.OpenAsync(ct).ConfigureAwait(false);

            string journalMode;
            await using (var jmCmd = conn.CreateCommand())
            {
                jmCmd.CommandText = "PRAGMA journal_mode;";
                journalMode = Convert.ToString(await jmCmd.ExecuteScalarAsync(ct).ConfigureAwait(false)) ?? "unknown";
            }

            long userVersion;
            await using (var uvCmd = conn.CreateCommand())
            {
                uvCmd.CommandText = "PRAGMA user_version;";
                userVersion = Convert.ToInt64(await uvCmd.ExecuteScalarAsync(ct).ConfigureAwait(false));
            }

            if (!string.Equals(journalMode, "wal", StringComparison.OrdinalIgnoreCase))
            {
                checks.Add(new DoctorCheckItem(
                    "storage.sqlite",
                    "storage",
                    "WARN",
                    $"SQLite database readable (schema v{userVersion}), but journal_mode is '{journalMode}' (expected 'wal').",
                    "Restart Haspra so DbFirstSchemaInitializer re-applies WAL pragmas."));
                return;
            }

            checks.Add(new DoctorCheckItem(
                "storage.sqlite",
                "storage",
                "OK",
                $"SQLite WAL database healthy (schema v{userVersion}, journal_mode={journalMode})."));
        }
        catch (Exception ex)
        {
            checks.Add(new DoctorCheckItem(
                "storage.sqlite",
                "storage",
                "ERROR",
                $"SQLite health check failed ({ex.GetType().Name}): {ex.Message}",
                $"Verify read access and integrity of {databasePath}."));
        }
    }

    private static async Task CheckSdlcPackAsync(
        HaspraOptions? opts,
        IEmbeddedSdlcPackProvider? embeddedPack,
        Func<CancellationToken, Task<bool>> nodeProbe,
        List<DoctorCheckItem> checks,
        CancellationToken ct)
    {
        if (opts is null)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(opts.SdlcBundlePath))
        {
            var bundle = SdlcBundleLayoutResolver.ValidateBundle(opts.SdlcBundlePath);
            if (!bundle.DirectoryExists)
            {
                checks.Add(new DoctorCheckItem(
                    "sdlc.bundle",
                    "sdlc",
                    "ERROR",
                    $"Configured SdlcBundlePath directory does not exist: '{opts.SdlcBundlePath}'.",
                    "Fix SdlcBundlePath in Dashboard :5101 or switch to the built-in pack with 'haspra setup --sdlc-bundle builtin'."));
                return;
            }

            if (bundle.GuardrailsScriptPath is null)
            {
                checks.Add(new DoctorCheckItem(
                    "sdlc.bundle",
                    "sdlc",
                    "ERROR",
                    $"Configured SdlcBundlePath '{opts.SdlcBundlePath}' is missing hooks/sdlc-guardrails.mjs.",
                    "Link a valid bundle or switch to the zero-Node built-in pack ('haspra setup --sdlc-bundle builtin')."));
                return;
            }

            if (!await nodeProbe(ct).ConfigureAwait(false))
            {
                checks.Add(new DoctorCheckItem(
                    "sdlc.bundle",
                    "sdlc",
                    "ERROR",
                    "Custom SdlcBundlePath is configured, but Node.js runtime was not found on PATH.",
                    "Install Node.js or switch to the zero-Node built-in SDLC pack ('haspra setup --sdlc-bundle builtin')."));
                return;
            }

            if (bundle.VerifyGateScriptPath is null)
            {
                checks.Add(new DoctorCheckItem(
                    "sdlc.bundle",
                    "sdlc",
                    "WARN",
                    $"Custom SdlcBundlePath linked ('{opts.SdlcBundlePath}'), but scripts/verify-gate.mjs was not found.",
                    "Install verify-gate.mjs or switch to the built-in native verify_gate pack."));
                return;
            }

            checks.Add(new DoctorCheckItem(
                "sdlc.bundle",
                "sdlc",
                "OK",
                $"Custom SdlcBundlePath linked and healthy ('{opts.SdlcBundlePath}')."));
            return;
        }

        if (opts.UseBuiltInSdlcPack == true)
        {
            var pack = embeddedPack ?? new EmbeddedSdlcPackProvider();
            checks.Add(new DoctorCheckItem(
                "sdlc.pack",
                "sdlc",
                "OK",
                $"Built-in Embedded SDLC Pack active (v{pack.PackVersion}: {pack.GetAgents().Count} agents, {pack.GetRules().Count} rules, {pack.GetSkills().Count} skills; native guardrails & verify_gate; zero Node.js required)."));
            return;
        }

        if (opts.UseBuiltInSdlcPack is null)
        {
            // Option 1A Strict Non-Breaking Upgrade Hint
            checks.Add(new DoctorCheckItem(
                "sdlc.pack",
                "sdlc",
                "WARN",
                "Built-in SDLC Pack is available in v1.1.0 (currently in legacy SilentSkip mode).",
                "Enable with 1 click in Admin Console :5101 or run: haspra setup --non-interactive --sdlc-bundle builtin"));
            return;
        }

        checks.Add(new DoctorCheckItem(
            "sdlc.pack",
            "sdlc",
            "OK",
            "SDLC pack explicitly disabled (SilentSkip; built-in Gate 1-5 security policies remain active)."));
    }

    private static async Task CheckWorkspacesAsync(
        HaspraOptions? opts,
        IWorkspacePathGuard pathGuard,
        IGitContextService? gitContextService,
        IDbContextFactory<HaspraDbContext>? dbContextFactory,
        List<DoctorCheckItem> checks,
        CancellationToken ct)
    {
        var workspaces = new Dictionary<string, (string RootPath, IReadOnlyList<string> ProtectedBranches)>(StringComparer.OrdinalIgnoreCase);

        if (opts?.Workspaces is not null)
        {
            foreach (var ws in opts.Workspaces)
            {
                if (!string.IsNullOrWhiteSpace(ws.Alias) && !string.IsNullOrWhiteSpace(ws.RootPath))
                {
                    workspaces[ws.Alias] = (ws.RootPath, ws.ProtectedBranches);
                }
            }
        }

        if (dbContextFactory is not null)
        {
            try
            {
                await using var db = await dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
                var dbRows = await db.Workspaces.AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
                foreach (var row in dbRows)
                {
                    if (!row.Enabled) continue;
                    workspaces[row.Alias] = (row.RootPath, row.GetProtectedBranches());
                }
            }
            catch
            {
                // DB may not be initialized yet; config.json workspaces still checked above.
            }
        }

        if (workspaces.Count == 0)
        {
            checks.Add(new DoctorCheckItem(
                "workspaces.inventory",
                "workspaces",
                "WARN",
                "No workspaces registered yet.",
                "Add a workspace via Admin Console :5101 or 'haspra setup'."));
            return;
        }

        foreach (var kvp in workspaces.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase))
        {
            var alias = kvp.Key;
            var (rootPath, protectedBranches) = kvp.Value;

            var guard = pathGuard.ValidateWorkspaceRootPath(rootPath);
            if (!guard.IsAllowed)
            {
                checks.Add(new DoctorCheckItem(
                    $"workspace.{alias}",
                    "workspaces",
                    "ERROR",
                    $"Workspace '{alias}' rejected by Gate 2 ({guard.Error?.ErrorCode}): {guard.Error?.Message}"));
                continue;
            }

            var canonical = guard.ResolvedFullPath ?? Path.GetFullPath(rootPath);
            if (!Directory.Exists(canonical))
            {
                checks.Add(new DoctorCheckItem(
                    $"workspace.{alias}",
                    "workspaces",
                    "ERROR",
                    $"Workspace '{alias}' path does not exist on disk: '{rootPath}'."));
                continue;
            }

            if (gitContextService is not null)
            {
                var branchInfo = await gitContextService
                    .GetBranchInfoAsync(canonical, protectedBranches, ct)
                    .ConfigureAwait(false);

                if (branchInfo.IsGitRepository && branchInfo.IsOnProtectedBranch)
                {
                    checks.Add(new DoctorCheckItem(
                        $"workspace.{alias}",
                        "workspaces",
                        "WARN",
                        $"Workspace '{alias}' is on protected branch '{branchInfo.CurrentBranch}' (apply_edits blocked by Gate 2).",
                        "Switch to a feature branch before making edits: git checkout -b feat/<slug>"));
                    continue;
                }

                var branchText = branchInfo.IsGitRepository ? $"git branch '{branchInfo.CurrentBranch}'" : "non-git directory";
                checks.Add(new DoctorCheckItem(
                    $"workspace.{alias}",
                    "workspaces",
                    "OK",
                    $"Workspace '{alias}' reachable ({branchText})."));
            }
            else
            {
                checks.Add(new DoctorCheckItem(
                    $"workspace.{alias}",
                    "workspaces",
                    "OK",
                    $"Workspace '{alias}' path exists."));
            }
        }
    }

    private static async Task<bool> DefaultProbeLoopbackPortAsync(int port, CancellationToken ct)
    {
        try
        {
            using var client = new TcpClient();
            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(250));
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
            await client.ConnectAsync(IPAddress.Loopback, port, linkedCts.Token).ConfigureAwait(false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool DefaultIsRipgrepAvailable()
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        var dirs = pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string[] names = OperatingSystem.IsWindows() ? ["rg.exe", "rg.cmd", "rg"] : ["rg"];

        foreach (var dir in dirs)
        {
            foreach (var name in names)
            {
                try
                {
                    if (File.Exists(Path.Combine(dir, name)))
                    {
                        return true;
                    }
                }
                catch
                {
                    // Ignore inaccessible PATH dir
                }
            }
        }

        return false;
    }

    public static void WriteUsage(TextWriter writer)
    {
        writer.WriteLine("Usage: haspra doctor [options]");
        writer.WriteLine("Options:");
        writer.WriteLine("  --json    Output structured machine-readable diagnostic JSON");
        writer.WriteLine("Exit codes:");
        writer.WriteLine("  0 = healthy, 1 = critical error(s), 2 = warning(s) only");
    }
}
