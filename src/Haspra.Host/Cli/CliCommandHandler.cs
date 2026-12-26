using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Haspra.Core.Common;
using Haspra.Core.Data;
using Haspra.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Haspra.Host.Cli;

public static class CliCommandHandler
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    internal static Task WriteFileAtomicAsync(
        string filePath,
        string content,
        bool restrictUnixPermissions,
        CancellationToken ct = default) =>
        AtomicFileWriter.WriteTextAtomicAsync(filePath, content, restrictUnixPermissions, ct);

    public static async Task<bool> EnsureDefaultConfigFileAsync(
        IHaspraPathProvider pathProvider,
        CancellationToken ct = default)
    {
        pathProvider.EnsureDirectoriesExist();
        if (File.Exists(pathProvider.ConfigFilePath))
        {
            return false;
        }

        // Flat config.json format matching Haspra Specification.md §5
        // Option 1A: brand-new installs enable the built-in embedded SDLC pack explicitly.
        var defaultOptions = new HaspraOptions { UseBuiltInSdlcPack = true };
        var json = JsonSerializer.Serialize(defaultOptions, JsonOptions);
        await WriteFileAtomicAsync(pathProvider.ConfigFilePath, json, restrictUnixPermissions: true, ct).ConfigureAwait(false);
        return true;
    }

    public static bool IsCliInvocation(string[] args)
    {
        if (args.Length == 0) return false;

        var cmd = args[0].Trim().ToLowerInvariant();
        return cmd is "init"
            or "check-config"
            or "doctor"
            or "clients"
            or "guardrail-check"
            or "token"
            or "setup"
            or "service"
            or "update"
            or "--stdio"
            or "version"
            or "--version"
            or "-v"
            or "help"
            or "--help"
            or "-h";
    }

    public static async Task<int?> TryHandleStandaloneAsync(
        string[] args,
        CancellationToken ct = default,
        TextWriter? stdout = null,
        TextWriter? stderr = null,
        TextReader? stdin = null)
    {
        if (args.Length == 0) return null;

        var outWriter = stdout ?? Console.Out;
        var errWriter = stderr ?? Console.Error;
        var cmd = args[0].Trim().ToLowerInvariant();

        if (cmd is "version" or "--version" or "-v")
        {
            outWriter.WriteLine($"haspra {HaspraVersion.DisplayVersion} ({SelfUpdateCommand.GetCurrentRid()})");
            return 0;
        }

        if (cmd is "help" or "--help" or "-h")
        {
            WriteHelp(outWriter);
            return 0;
        }

        if (cmd == "guardrail-check")
        {
            return await HandleGuardrailCheckAsync(stdin ?? Console.In, outWriter, ct).ConfigureAwait(false);
        }

        if (cmd == "clients")
        {
            return await ClientsSyncCommand.ExecuteAsync(args, outWriter, errWriter, ct).ConfigureAwait(false);
        }

        if (cmd == "service")
        {
            return await ServiceManagerCommand.ExecuteAsync(args, outWriter, errWriter, ct).ConfigureAwait(false);
        }

        if (cmd == "update")
        {
            return await SelfUpdateCommand.ExecuteAsync(args, outWriter, errWriter, ct).ConfigureAwait(false);
        }

        return null;
    }

    private const int MaxGuardrailStdinChars = 256 * 1024;
    private static readonly JsonSerializerOptions CompactJsonOptions = new(JsonSerializerDefaults.Web);

    internal static async Task<int> HandleGuardrailCheckAsync(
        TextReader stdin,
        TextWriter stdout,
        CancellationToken ct = default)
    {
        try
        {
            var sb = new StringBuilder();
            var buffer = new char[4096];
            var total = 0;
            while (true)
            {
                var read = await stdin.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
                if (read == 0) break;

                total += read;
                if (total > MaxGuardrailStdinChars)
                {
                    var oversizedDecision = BuiltInSdlcGuardrailEvaluator.IsFailClosedEnabled()
                        ? new BuiltInGuardrailHookDecision(
                            "deny",
                            "[SDLC Guardrail] Oversized hook stdin payload blocked (fail-closed).")
                        : new BuiltInGuardrailHookDecision("allow");
                    await stdout.WriteLineAsync(JsonSerializer.Serialize(oversizedDecision, CompactJsonOptions)).ConfigureAwait(false);
                    return 0;
                }

                sb.Append(buffer, 0, read);
            }

            var decision = BuiltInSdlcGuardrailEvaluator.HandleStdinPayload(sb.ToString());
            await stdout.WriteLineAsync(JsonSerializer.Serialize(decision, CompactJsonOptions)).ConfigureAwait(false);
            return 0;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var fallback = BuiltInSdlcGuardrailEvaluator.IsFailClosedEnabled()
                ? new BuiltInGuardrailHookDecision(
                    "deny",
                    "[SDLC Guardrail] Unexpected hook runtime error blocked (fail-closed; set SDLC_GUARDRAIL_FAIL_CLOSED=0 to allow).")
                : new BuiltInGuardrailHookDecision("allow");
            await stdout.WriteLineAsync(JsonSerializer.Serialize(fallback, CompactJsonOptions)).ConfigureAwait(false);
            return 0;
        }
    }

    public static async Task<int?> TryHandleAsync(
        string[] args,
        IHaspraPathProvider pathProvider,
        IBearerTokenAuthService authService,
        IWorkspacePathGuard pathGuard,
        IOptions<HaspraOptions> options,
        CancellationToken ct = default,
        TextWriter? stdout = null,
        TextWriter? stderr = null,
        TextReader? stdin = null,
        IDbContextFactory<HaspraDbContext>? dbContextFactory = null,
        DbFirstSchemaInitializer? dbInitializer = null,
        IGitContextService? gitContextService = null,
        IEmbeddedSdlcPackProvider? embeddedSdlcPack = null)
    {
        if (args.Length == 0) return null;

        var outWriter = stdout ?? Console.Out;
        var errWriter = stderr ?? Console.Error;

        var standaloneExit = await TryHandleStandaloneAsync(args, ct, outWriter, errWriter, stdin).ConfigureAwait(false);
        if (standaloneExit.HasValue)
        {
            return standaloneExit.Value;
        }

        var cmd = args[0].Trim().ToLowerInvariant();
        if (cmd == "doctor")
        {
            return await DoctorCommand.ExecuteAsync(
                args,
                pathProvider,
                pathGuard,
                options,
                gitContextService: gitContextService,
                dbContextFactory: dbContextFactory,
                embeddedSdlcPack: embeddedSdlcPack,
                stdout: outWriter,
                stderr: errWriter,
                ct: ct).ConfigureAwait(false);
        }

        if (cmd == "setup")
        {
            return await SetupWizardCommand.ExecuteAsync(
                args,
                pathProvider,
                authService,
                pathGuard,
                stdin: stdin,
                stdout: outWriter,
                stderr: errWriter,
                cloudflaredDirOverride: null,
                dbContextFactory: dbContextFactory,
                dbInitializer: dbInitializer,
                ct: ct).ConfigureAwait(false);
        }

        if (cmd == "init")
        {
            var created = await EnsureDefaultConfigFileAsync(pathProvider, ct).ConfigureAwait(false);
            outWriter.WriteLine(created
                ? $"Created default config at: {pathProvider.ConfigFilePath}"
                : $"Config already exists at: {pathProvider.ConfigFilePath}");

            var bootstrap = await authService.EnsureInitializedAsync(ct).ConfigureAwait(false);
            PrintBootstrapSecretsIfCreated(bootstrap, outWriter);
            return 0;
        }

        if (cmd == "check-config")
        {
            var failures = new List<string>();
            var warnings = new List<string>();
            HaspraOptions opts;
            try
            {
                opts = options.Value;
            }
            catch (OptionsValidationException ex)
            {
                errWriter.WriteLine("Configuration validation failed:");
                foreach (var failure in ex.Failures) errWriter.WriteLine($"  - {failure}");
                return 1;
            }

            var result = new HaspraOptionsValidator().Validate(null, opts);
            if (result.Failed && result.Failures is not null)
            {
                failures.AddRange(result.Failures);
            }

            foreach (var ws in opts.Workspaces)
            {
                if (string.IsNullOrWhiteSpace(ws.RootPath)) continue;

                var guard = pathGuard.ValidateWorkspaceRootPath(ws.RootPath);
                if (!guard.IsAllowed)
                {
                    failures.Add($"Workspace '{ws.Alias}' root path rejected ({guard.Error?.ErrorCode}): {guard.Error?.Message}");
                    continue;
                }

                var canonicalRoot = guard.ResolvedFullPath ?? Path.GetFullPath(ws.RootPath);
                if (!Directory.Exists(canonicalRoot))
                {
                    failures.Add($"Workspace '{ws.Alias}' root path does not exist on disk: '{ws.RootPath}'.");
                }
            }

            if (!string.IsNullOrWhiteSpace(opts.SdlcBundlePath))
            {
                var bundle = SdlcBundleLayoutResolver.ValidateBundle(opts.SdlcBundlePath);
                if (!bundle.DirectoryExists)
                {
                    failures.Add($"SdlcBundlePath directory does not exist: '{opts.SdlcBundlePath}'.");
                }
                else
                {
                    if (bundle.GuardrailsScriptPath is null)
                    {
                        failures.Add($"SdlcBundlePath is configured ('{opts.SdlcBundlePath}'), but 'hooks/sdlc-guardrails.mjs' was not found in flat, monorepo (plugins/antigravity-sdlc), or installed (config/plugins/antigravity-sdlc) layout.");
                    }
                    else if (bundle.VerifyGateScriptPath is null)
                    {
                        warnings.Add($"WARNING: 'scripts/verify-gate.mjs' was not found under SdlcBundlePath '{opts.SdlcBundlePath}' — preset 'verify_gate' will be unavailable (regular run_checks remain active).");
                    }

                    if (!await IsNodeRuntimeAvailableAsync(ct).ConfigureAwait(false))
                    {
                        failures.Add("SdlcBundlePath is configured, but 'node --version' failed or Node.js runtime was not found in PATH.");
                    }
                }
            }

            if (failures.Count > 0)
            {
                errWriter.WriteLine("Configuration validation failed:");
                foreach (var failure in failures) errWriter.WriteLine($"  - {failure}");
                return 1;
            }

            foreach (var warning in warnings)
            {
                outWriter.WriteLine(warning);
            }

            outWriter.WriteLine("Configuration is valid.");
            return 0;
        }

        if (cmd == "token")
        {
            if (args.Length < 2 || !string.Equals(args[1].Trim(), "rotate", StringComparison.OrdinalIgnoreCase))
            {
                errWriter.WriteLine("Usage: haspra token rotate --mode grace_10m|revoke_now");
                return 1;
            }

            string? mode = null;
            for (var i = 2; i < args.Length; i++)
            {
                var arg = args[i].Trim();
                if (string.Equals(arg, "--mode", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    mode = args[++i].Trim().ToLowerInvariant();
                }
                else if (arg.StartsWith("--mode=", StringComparison.OrdinalIgnoreCase))
                {
                    mode = arg["--mode=".Length..].Trim().ToLowerInvariant();
                }
            }

            if (mode is not ("grace_10m" or "revoke_now"))
            {
                errWriter.WriteLine("Invalid or missing --mode. Usage: haspra token rotate --mode grace_10m|revoke_now");
                return 1;
            }

            var rotated = await authService.RotateStaticTokenAsync(mode, ct).ConfigureAwait(false);
            outWriter.WriteLine("============================================================");
            outWriter.WriteLine("HASPRA STATIC TOKEN ROTATED (SHOWN ONCE - SAVE SECURELY!)");
            outWriter.WriteLine("============================================================");
            outWriter.WriteLine($"Mode              : {mode}");
            outWriter.WriteLine($"Static Bearer PAT : {rotated.PlaintextToken}");
            outWriter.WriteLine($"Fingerprint       : {rotated.TokenStatus.ActiveFingerprint}");
            if (rotated.TokenStatus.PreviousExpiresUtc.HasValue)
            {
                outWriter.WriteLine($"Previous Expires  : {rotated.TokenStatus.PreviousExpiresUtc.Value:O}");
            }
            outWriter.WriteLine("============================================================");
            return 0;
        }

        return null;
    }

    public static void WriteHelp(TextWriter? stdout = null)
    {
        var outWriter = stdout ?? Console.Out;
        outWriter.WriteLine($"Haspra {HaspraVersion.DisplayVersion} — Local Workspace MCP & Admin Daemon");
        outWriter.WriteLine();
        outWriter.WriteLine("Usage:");
        outWriter.WriteLine("  haspra                                     Start MCP (:5100) + Admin UI (:5101) daemon");
        outWriter.WriteLine("  haspra --stdio                             Start local stdio MCP server (zero open ports, logs to stderr)");
        outWriter.WriteLine("  haspra setup [--non-interactive ...]       Interactive setup wizard (domain, tunnel, workspace)");
        outWriter.WriteLine("  haspra doctor [--json]                     Run cross-OS diagnostics (ports, secrets, SQLite WAL, rg, SDLC pack, workspaces)");
        outWriter.WriteLine("  haspra clients <detect|sync|unsync> [...]  Opt-in sync of built-in SDLC pack to Antigravity/Claude/Codex/Cursor/OpenCode/Copilot/Standard");
        outWriter.WriteLine("  haspra service <install|uninstall|restart|status>  Manage OS background service [--with-tunnel <id>] [--user] [--dry-run]");
        outWriter.WriteLine("  haspra update [--check] [--version vX.Y.Z]         Verified SHA-256 self-updater from GitHub Releases [--restart|--no-restart] [--sync-clients]");
        outWriter.WriteLine("  haspra init                                Create default config.json and bootstrap secrets");
        outWriter.WriteLine("  haspra check-config                        Validate config.json, workspace paths, and runtime prerequisites");
        outWriter.WriteLine("  haspra guardrail-check                     Evaluate PreToolUse JSON payload from stdin via built-in SDLC guardrails (zero Node.js)");
        outWriter.WriteLine("  haspra token rotate --mode <mode>          Rotate static bearer PAT (grace_10m | revoke_now)");
        outWriter.WriteLine("  haspra --version, -v, version              Print Haspra version");
        outWriter.WriteLine("  haspra --help, -h, help                    Show this help message");
    }

    public static void PrintBootstrapSecretsIfCreated(SecretBootstrapResult bootstrap, TextWriter? stdout = null)
    {
        if (!bootstrap.WasCreated) return;
        var outWriter = stdout ?? Console.Out;
        outWriter.WriteLine("============================================================");
        outWriter.WriteLine("HASPRA FIRST-RUN CREDENTIALS (SHOWN ONCE — SAVE SECURELY!)");
        outWriter.WriteLine("============================================================");
        outWriter.WriteLine($"OAuth Client ID     : {bootstrap.OAuthClientId}");
        outWriter.WriteLine($"OAuth Client Secret : {bootstrap.PlaintextOAuthClientSecret}");
        outWriter.WriteLine($"Static Bearer PAT   : {bootstrap.PlaintextStaticPat}");
        outWriter.WriteLine("============================================================");
    }

    private static Task<bool> IsNodeRuntimeAvailableAsync(CancellationToken ct) =>
        NodeRuntimeProbe.IsNodeAvailableAsync(ct, timeoutSeconds: 5);
}
