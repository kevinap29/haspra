using System.Text.Json;
using System.Text.RegularExpressions;
using Haspra.Core.Common;
using Haspra.Core.Data;
using Haspra.Core.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Haspra.Host.Cli;

public static partial class SetupWizardCommand
{
    private const int MaxWorkspacePromptAttempts = 20;
    private const int MaxSdlcPromptAttempts = 10;

    private static readonly JsonSerializerOptions ReadJsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly JsonSerializerOptions WriteJsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{1,31}$", RegexOptions.CultureInvariant)]
    private static partial Regex WorkspaceAliasRegex();

    private enum ProxyMode
    {
        CloudflareNamedTunnel = 1,
        CloudflareQuickTunnel = 2,
        ReverseProxy = 3
    }

    private sealed class ParsedArgs
    {
        public bool ShowHelp { get; set; }
        public bool NonInteractive { get; set; }
        public string? Domain { get; set; }
        public string? Proxy { get; set; }
        public string? TunnelUuid { get; set; }
        public bool? WriteCloudflaredConfig { get; set; }
        public string? WorkspaceAlias { get; set; }
        public string? WorkspacePath { get; set; }
        public string? SdlcBundle { get; set; }
    }

    public static async Task<int> ExecuteAsync(
        string[] args,
        IHaspraPathProvider pathProvider,
        IBearerTokenAuthService authService,
        IWorkspacePathGuard pathGuard,
        TextReader? stdin = null,
        TextWriter? stdout = null,
        TextWriter? stderr = null,
        string? cloudflaredDirOverride = null,
        IDbContextFactory<HaspraDbContext>? dbContextFactory = null,
        DbFirstSchemaInitializer? dbInitializer = null,
        CancellationToken ct = default,
        string? homeDirOverride = null)
    {
        var inReader = stdin ?? Console.In;
        var outWriter = stdout ?? Console.Out;
        var errWriter = stderr ?? Console.Error;

        if (!TryParseArgs(args, out var parsed, out var argError))
        {
            errWriter.WriteLine(argError);
            WriteUsage(errWriter);
            return 1;
        }

        if (parsed.ShowHelp)
        {
            WriteUsage(outWriter);
            return 0;
        }

        pathProvider.EnsureDirectoriesExist();

        // Step 1: Load existing config.json if present (fallback to defaults with Option 1A built-in pack for fresh installs)
        var isNewConfig = !File.Exists(pathProvider.ConfigFilePath);
        var config = await LoadExistingOrDefaultConfigAsync(pathProvider, errWriter, ct).ConfigureAwait(false);
        if (isNewConfig && config.UseBuiltInSdlcPack is null)
        {
            config.UseBuiltInSdlcPack = true;
        }

        outWriter.WriteLine($"Haspra Setup Wizard ({HaspraVersion.DisplayVersion})");
        outWriter.WriteLine("============================================================");

        // Step 2: Public HTTPS hostname
        var existingPublicHost = ExtractExistingPublicHost(config.PublicMcpUrl);
        string? publicHost;

        if (parsed.NonInteractive)
        {
            if (parsed.Domain is not null)
            {
                if (!TryNormalizePublicHost(parsed.Domain, out publicHost, out var hostErr))
                {
                    errWriter.WriteLine($"Invalid --domain value: {hostErr}");
                    return 1;
                }
            }
            else
            {
                publicHost = existingPublicHost;
            }
        }
        else
        {
            publicHost = PromptPublicHost(inReader, outWriter, errWriter, existingPublicHost, config.McpPort);
        }

        if (!string.IsNullOrWhiteSpace(publicHost))
        {
            config.PublicMcpUrl = $"https://{publicHost}/mcp";
            EnsureAllowedHosts(config, publicHost);
        }
        else
        {
            config.PublicMcpUrl = $"http://127.0.0.1:{config.McpPort}/mcp";
            EnsureAllowedHosts(config, publicHost: null);
        }

        // Step 3: Proxy / Tunnel mode
        ProxyMode proxyMode;
        if (parsed.NonInteractive)
        {
            var rawProxy = parsed.Proxy ?? "1";
            if (!TryParseProxyMode(rawProxy, out proxyMode))
            {
                errWriter.WriteLine($"Invalid --proxy mode '{rawProxy}'. Expected: 1|2|3|cloudflare-named|cloudflare-quick|caddy.");
                return 1;
            }
        }
        else
        {
            proxyMode = PromptProxyMode(inReader, outWriter, errWriter);
        }

        config.TrustCloudflareHeaders = proxyMode is ProxyMode.CloudflareNamedTunnel or ProxyMode.CloudflareQuickTunnel;

        string? configuredTunnelUuid = null;
        if (proxyMode == ProxyMode.CloudflareNamedTunnel && !string.IsNullOrWhiteSpace(publicHost))
        {
            var cloudflaredDir = !string.IsNullOrWhiteSpace(cloudflaredDirOverride)
                ? cloudflaredDirOverride
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cloudflared");

            var detectedCredentials = DetectCloudflaredCredentials(cloudflaredDir);
            if (detectedCredentials.Count > 0)
            {
                outWriter.WriteLine($"Detected Cloudflare Tunnel credential(s) in {cloudflaredDir}:");
                foreach (var cred in detectedCredentials)
                {
                    outWriter.WriteLine($"  - {cred.TunnelUuid}");
                }
            }

            string? chosenUuid;
            bool shouldWriteYml;

            if (parsed.NonInteractive)
            {
                chosenUuid = parsed.TunnelUuid ?? (detectedCredentials.Count > 0 ? detectedCredentials[0].TunnelUuid : null);
                if (!string.IsNullOrWhiteSpace(chosenUuid))
                {
                    if (!Guid.TryParse(chosenUuid, out var parsedGuid))
                    {
                        errWriter.WriteLine($"Invalid --tunnel-uuid '{chosenUuid}'. Expected a valid UUID.");
                        return 1;
                    }

                    chosenUuid = parsedGuid.ToString("D");
                }

                shouldWriteYml = !string.IsNullOrWhiteSpace(chosenUuid) && (parsed.WriteCloudflaredConfig ?? true);
            }
            else
            {
                var defaultUuid = detectedCredentials.Count > 0 ? detectedCredentials[0].TunnelUuid : null;
                chosenUuid = PromptTunnelUuid(inReader, outWriter, errWriter, defaultUuid);
                shouldWriteYml = false;

                if (!string.IsNullOrWhiteSpace(chosenUuid))
                {
                    var configYmlPath = Path.Combine(cloudflaredDir, "config.yml");
                    shouldWriteYml = PromptYesNo(inReader, outWriter, $"Write/update {configYmlPath}?", defaultYes: true);
                }
            }

            if (!string.IsNullOrWhiteSpace(chosenUuid))
            {
                configuredTunnelUuid = chosenUuid;
                if (shouldWriteYml)
                {
                    var matchedCred = detectedCredentials.FirstOrDefault(
                        c => string.Equals(c.TunnelUuid, chosenUuid, StringComparison.OrdinalIgnoreCase));
                    var credFilePath = matchedCred.FullPath ?? Path.Combine(cloudflaredDir, $"{chosenUuid}.json");
                    var configYmlPath = Path.Combine(cloudflaredDir, "config.yml");

                    var yamlContent = BuildCloudflaredConfigYaml(chosenUuid, credFilePath, publicHost, config.McpPort);
                    Directory.CreateDirectory(cloudflaredDir);
                    await CliCommandHandler.WriteFileAtomicAsync(
                        configYmlPath,
                        yamlContent,
                        restrictUnixPermissions: false,
                        ct).ConfigureAwait(false);

                    outWriter.WriteLine($"Wrote Cloudflare Tunnel config to: {configYmlPath}");
                }
            }
        }

        // Step 4: Optional initial workspace
        WorkspaceSeedOptions? addedWorkspace = null;
        if (parsed.NonInteractive)
        {
            var hasAlias = !string.IsNullOrWhiteSpace(parsed.WorkspaceAlias);
            var hasPath = !string.IsNullOrWhiteSpace(parsed.WorkspacePath);
            if (hasAlias != hasPath)
            {
                errWriter.WriteLine("Both --workspace-alias and --workspace-path must be provided together.");
                return 1;
            }

            if (hasAlias && hasPath)
            {
                if (!TryValidateWorkspaceInput(
                    parsed.WorkspaceAlias!,
                    parsed.WorkspacePath!,
                    pathGuard,
                    out var validated,
                    out var wsError))
                {
                    errWriter.WriteLine(wsError);
                    return 1;
                }

                UpsertWorkspaceSeed(config, validated);
                addedWorkspace = validated;
                outWriter.WriteLine($"Added workspace '{validated.Alias}' -> {validated.RootPath}");
            }
        }
        else
        {
            addedWorkspace = PromptOptionalWorkspace(inReader, outWriter, errWriter, pathGuard, config);
        }

        // Step 4b: Optional Antigravity SDLC bundle / Built-in SDLC pack
        if (parsed.NonInteractive || parsed.SdlcBundle is not null)
        {
            if (parsed.SdlcBundle is not null)
            {
                var cleanedArg = StripSurroundingQuotes(parsed.SdlcBundle.Trim());
                if (string.Equals(cleanedArg, "builtin", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(cleanedArg, "built-in", StringComparison.OrdinalIgnoreCase))
                {
                    config.SdlcBundlePath = null;
                    config.UseBuiltInSdlcPack = true;
                    outWriter.WriteLine("Configured SDLC pack: built-in embedded pack (zero Node.js required).");
                }
                else
                {
                    if (!TryValidateSdlcBundleInput(
                        parsed.SdlcBundle,
                        homeDirOverride,
                        out var validatedBundle,
                        out var bundleWarning,
                        out var bundleError))
                    {
                        errWriter.WriteLine(bundleError);
                        return 1;
                    }

                    config.SdlcBundlePath = validatedBundle;
                    if (validatedBundle is null)
                    {
                        config.UseBuiltInSdlcPack = false;
                    }

                    if (!string.IsNullOrWhiteSpace(bundleWarning))
                    {
                        outWriter.WriteLine(bundleWarning);
                    }

                    outWriter.WriteLine(validatedBundle is not null
                        ? $"Configured SDLC bundle: {validatedBundle}"
                        : "SDLC bundle disabled (SilentSkip).");
                }
            }
        }
        else
        {
            var (selectedBundlePath, selectedUseBuiltIn) = PromptOptionalSdlcBundle(
                inReader,
                outWriter,
                errWriter,
                config.SdlcBundlePath,
                config.UseBuiltInSdlcPack,
                homeDirOverride);
            config.SdlcBundlePath = selectedBundlePath;
            config.UseBuiltInSdlcPack = selectedUseBuiltIn;
        }

        // Step 5: Validate and atomically persist config.json (UTF-8 no BOM, 0600 on Unix)
        var validation = new HaspraOptionsValidator().Validate(null, config);
        if (validation.Failed && validation.Failures is not null)
        {
            errWriter.WriteLine("Generated configuration failed validation:");
            foreach (var failure in validation.Failures)
            {
                errWriter.WriteLine($"  - {failure}");
            }
            return 1;
        }

        var configJson = JsonSerializer.Serialize(config, WriteJsonOptions);
        await CliCommandHandler.WriteFileAtomicAsync(
            pathProvider.ConfigFilePath,
            configJson,
            restrictUnixPermissions: true,
            ct).ConfigureAwait(false);
        outWriter.WriteLine($"Saved configuration to: {pathProvider.ConfigFilePath}");

        // Persist workspace into SQLite if DB is initialized (or initializer provided)
        if (addedWorkspace is not null && dbContextFactory is not null)
        {
            await SyncWorkspaceToDatabaseIfAvailableAsync(
                pathProvider,
                addedWorkspace,
                dbContextFactory,
                dbInitializer,
                ct).ConfigureAwait(false);
        }

        // Step 6: Initialize secrets & print summary (never print raw secrets if already initialized)
        var bootstrap = await authService.EnsureInitializedAsync(ct).ConfigureAwait(false);
        if (bootstrap.WasCreated)
        {
            CliCommandHandler.PrintBootstrapSecretsIfCreated(bootstrap, outWriter);
            outWriter.WriteLine($"Public MCP URL      : {config.PublicMcpUrl}");
        }
        else
        {
            var status = await authService.GetStatusAsync(ct).ConfigureAwait(false);
            outWriter.WriteLine("============================================================");
            outWriter.WriteLine("HASPRA EXISTING CREDENTIALS (RAW SECRETS NOT RE-DISPLAYED)");
            outWriter.WriteLine("============================================================");
            outWriter.WriteLine($"Public MCP URL      : {config.PublicMcpUrl}");
            outWriter.WriteLine($"OAuth Client ID     : {status.OAuth.ClientId}");
            outWriter.WriteLine($"PAT Fingerprint     : {status.ActiveFingerprint}");
            outWriter.WriteLine($"OAuth Secret FP     : {status.OAuth.ClientSecretFingerprint}");
            outWriter.WriteLine("============================================================");
        }

        // Step 7: Clear next steps
        outWriter.WriteLine();
        outWriter.WriteLine("Setup complete! Next steps:");
        if (!string.IsNullOrWhiteSpace(configuredTunnelUuid))
        {
            outWriter.WriteLine($"  1. Install background service: haspra service install --with-tunnel {configuredTunnelUuid}");
        }
        else
        {
            outWriter.WriteLine("  1. Install background service: haspra service install");
        }
        outWriter.WriteLine("  2. Or start in foreground:     haspra");
        outWriter.WriteLine($"  3. Open local Admin Console:   http://127.0.0.1:{config.AdminPort}");
        outWriter.WriteLine("  4. Optional IDE client sync:   haspra clients sync --targets detected --dry-run");

        return 0;
    }

    public static string BuildCloudflaredConfigYaml(
        string tunnelUuid,
        string credentialsFilePath,
        string publicHost,
        int mcpPort)
    {
        if (ContainsControlChars(tunnelUuid) || ContainsControlChars(credentialsFilePath) || ContainsControlChars(publicHost))
        {
            throw new ArgumentException("Cloudflare Tunnel configuration values cannot contain control characters.");
        }

        var quotedCredentialsFile = "'" + credentialsFilePath.Replace("'", "''", StringComparison.Ordinal) + "'";

        return string.Join(
            '\n',
            $"tunnel: {tunnelUuid}",
            $"credentials-file: {quotedCredentialsFile}",
            "",
            "ingress:",
            $"  - hostname: {publicHost}",
            $"    service: http://127.0.0.1:{mcpPort}",
            "    originRequest:",
            "      keepAliveTimeout: 120s",
            "      connectTimeout: 15s",
            "  - service: http_status:404",
            "");
    }

    internal static bool TryNormalizePublicHost(string? raw, out string? host, out string? error)
    {
        host = null;
        error = null;

        if (string.IsNullOrWhiteSpace(raw))
        {
            return true;
        }

        var candidate = raw.Trim();
        if (ContainsControlChars(candidate))
        {
            error = "Hostname cannot contain control characters.";
            return false;
        }

        if (candidate.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            candidate = candidate["https://".Length..];
        }
        else if (candidate.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            candidate = candidate["http://".Length..];
        }

        var slashIdx = candidate.IndexOf('/');
        if (slashIdx >= 0)
        {
            candidate = candidate[..slashIdx];
        }

        candidate = candidate.Trim().TrimEnd('.').ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(candidate))
        {
            error = "Hostname is empty.";
            return false;
        }

        if (candidate.Any(char.IsWhiteSpace) ||
            candidate.IndexOfAny(['?', '#', '@', '\\', ':']) >= 0)
        {
            error = $"Hostname '{raw}' contains invalid characters.";
            return false;
        }

        var hostType = Uri.CheckHostName(candidate);
        if (hostType == UriHostNameType.Unknown ||
            !Uri.TryCreate($"https://{candidate}/mcp", UriKind.Absolute, out _))
        {
            error = $"'{raw}' is not a valid DNS hostname.";
            return false;
        }

        host = candidate;
        return true;
    }

    private static async Task<HaspraOptions> LoadExistingOrDefaultConfigAsync(
        IHaspraPathProvider pathProvider,
        TextWriter errWriter,
        CancellationToken ct)
    {
        if (!File.Exists(pathProvider.ConfigFilePath))
        {
            return new HaspraOptions();
        }

        try
        {
            var rawJson = await File.ReadAllTextAsync(pathProvider.ConfigFilePath, ct).ConfigureAwait(false);
            var loaded = JsonSerializer.Deserialize<HaspraOptions>(rawJson, ReadJsonOptions);
            loaded?.Normalize();
            return loaded ?? new HaspraOptions();
        }
        catch (Exception ex)
        {
            errWriter.WriteLine($"Warning: Could not parse existing config.json ({ex.Message}); starting from defaults.");
            return new HaspraOptions();
        }
    }

    private static string? ExtractExistingPublicHost(string? publicMcpUrl)
    {
        if (string.IsNullOrWhiteSpace(publicMcpUrl) ||
            !Uri.TryCreate(publicMcpUrl, UriKind.Absolute, out var uri) ||
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (string.Equals(uri.Host, "127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(uri.Host, "::1", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return uri.Host.ToLowerInvariant();
    }

    private static string? PromptPublicHost(
        TextReader stdin,
        TextWriter stdout,
        TextWriter stderr,
        string? existingPublicHost,
        int mcpPort)
    {
        var defaultLabel = existingPublicHost is not null
            ? existingPublicHost
            : $"local-only http://127.0.0.1:{mcpPort}/mcp";

        for (var attempt = 0; attempt < 5; attempt++)
        {
            stdout.Write($"Public HTTPS hostname (e.g., haspra.example.com) [Enter to keep {defaultLabel}]: ");
            var line = stdin.ReadLine();
            if (line is null)
            {
                return existingPublicHost;
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                return existingPublicHost;
            }

            if (TryNormalizePublicHost(line, out var normalized, out var error))
            {
                return normalized;
            }

            stderr.WriteLine($"Invalid hostname: {error}");
        }

        return existingPublicHost;
    }

    private static ProxyMode PromptProxyMode(TextReader stdin, TextWriter stdout, TextWriter stderr)
    {
        stdout.WriteLine("Select Proxy / Tunnel mode:");
        stdout.WriteLine("  [1] Cloudflare Named Tunnel (default)");
        stdout.WriteLine("  [2] Cloudflare Quick Tunnel");
        stdout.WriteLine("  [3] Caddy / Nginx / Reverse Proxy");

        for (var attempt = 0; attempt < 5; attempt++)
        {
            stdout.Write("Mode [1]: ");
            var line = stdin.ReadLine();
            if (line is null || string.IsNullOrWhiteSpace(line))
            {
                return ProxyMode.CloudflareNamedTunnel;
            }

            if (TryParseProxyMode(line, out var mode))
            {
                return mode;
            }

            stderr.WriteLine("Please enter 1, 2, or 3.");
        }

        return ProxyMode.CloudflareNamedTunnel;
    }

    private static bool TryParseProxyMode(string raw, out ProxyMode mode)
    {
        var normalized = raw.Trim().ToLowerInvariant();
        switch (normalized)
        {
            case "1":
            case "cloudflare":
            case "cloudflare-named":
            case "named":
                mode = ProxyMode.CloudflareNamedTunnel;
                return true;
            case "2":
            case "cloudflare-quick":
            case "quick":
                mode = ProxyMode.CloudflareQuickTunnel;
                return true;
            case "3":
            case "caddy":
            case "nginx":
            case "reverse-proxy":
            case "proxy":
                mode = ProxyMode.ReverseProxy;
                return true;
            default:
                mode = ProxyMode.CloudflareNamedTunnel;
                return false;
        }
    }

    private static List<(string TunnelUuid, string FullPath)> DetectCloudflaredCredentials(string cloudflaredDir)
    {
        var found = new List<(string TunnelUuid, string FullPath)>();
        if (!Directory.Exists(cloudflaredDir))
        {
            return found;
        }

        try
        {
            foreach (var file in Directory.EnumerateFiles(cloudflaredDir, "*.json", SearchOption.TopDirectoryOnly)
                .OrderBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase))
            {
                var stem = Path.GetFileNameWithoutExtension(file);
                if (Guid.TryParse(stem, out var parsedGuid))
                {
                    found.Add((parsedGuid.ToString("D"), Path.GetFullPath(file)));
                }
            }
        }
        catch
        {
            // Ignore unreadable directory entries
        }

        return found;
    }

    private static string? PromptTunnelUuid(
        TextReader stdin,
        TextWriter stdout,
        TextWriter stderr,
        string? defaultUuid)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            if (!string.IsNullOrWhiteSpace(defaultUuid))
            {
                stdout.Write($"Cloudflare Tunnel UUID [{defaultUuid}]: ");
            }
            else
            {
                stdout.Write("Cloudflare Tunnel UUID (Enter to skip config.yml): ");
            }

            var line = stdin.ReadLine();
            if (line is null)
            {
                return defaultUuid;
            }

            var trimmed = line.Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                return defaultUuid;
            }

            if (Guid.TryParse(trimmed, out var guid))
            {
                return guid.ToString("D");
            }

            stderr.WriteLine($"Invalid Tunnel UUID '{trimmed}'. Expected standard UUID format (xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx).");
        }

        return defaultUuid;
    }

    private static bool PromptYesNo(TextReader stdin, TextWriter stdout, string question, bool defaultYes)
    {
        stdout.Write(defaultYes ? $"{question} [Y/n]: " : $"{question} [y/N]: ");
        var line = stdin.ReadLine();
        if (line is null || string.IsNullOrWhiteSpace(line))
        {
            return defaultYes;
        }

        var trimmed = line.Trim().ToLowerInvariant();
        return trimmed is "y" or "yes";
    }

    private static WorkspaceSeedOptions? PromptOptionalWorkspace(
        TextReader stdin,
        TextWriter stdout,
        TextWriter stderr,
        IWorkspacePathGuard pathGuard,
        HaspraOptions config)
    {
        for (var attempt = 0; attempt < MaxWorkspacePromptAttempts; attempt++)
        {
            stdout.Write("Add initial workspace alias (e.g. my-app; Enter to skip): ");
            var aliasLine = stdin.ReadLine();
            if (aliasLine is null || string.IsNullOrWhiteSpace(aliasLine))
            {
                return null;
            }

            var alias = aliasLine.Trim().ToLowerInvariant();
            if (!WorkspaceAliasRegex().IsMatch(alias))
            {
                stderr.WriteLine($"Invalid workspace alias '{alias}'. Must match ^[a-z0-9][a-z0-9-]{{1,31}}$.");
                continue;
            }

            stdout.Write($"Local root directory for '{alias}' (Enter to skip): ");
            var pathLine = stdin.ReadLine();
            if (pathLine is null || string.IsNullOrWhiteSpace(pathLine))
            {
                return null;
            }

            if (!TryValidateWorkspaceInput(alias, pathLine, pathGuard, out var validated, out var error))
            {
                stderr.WriteLine(error);
                continue;
            }

            UpsertWorkspaceSeed(config, validated);
            stdout.WriteLine($"Registered workspace '{validated.Alias}' -> {validated.RootPath}");
            return validated;
        }

        return null;
    }

    private static (string? SdlcBundlePath, bool? UseBuiltInSdlcPack) PromptOptionalSdlcBundle(
        TextReader stdin,
        TextWriter stdout,
        TextWriter stderr,
        string? existingBundlePath,
        bool? existingUseBuiltIn,
        string? homeDirOverride)
    {
        var existing = string.IsNullOrWhiteSpace(existingBundlePath) ? null : existingBundlePath.Trim();
        var detectedGemini = SdlcBundleLayoutResolver.DetectDefaultGeminiBundlePath(homeDirOverride);
        var suggestedDefault = existing ?? detectedGemini;

        if (existing is null && detectedGemini is not null)
        {
            stdout.WriteLine($"Detected Antigravity SDLC bundle in {detectedGemini}.");
        }

        for (var attempt = 0; attempt < MaxSdlcPromptAttempts; attempt++)
        {
            if (suggestedDefault is not null)
            {
                stdout.Write($"Antigravity SDLC bundle path (Enter to use {suggestedDefault}, 'builtin' for built-in pack, 'none' to skip) [{suggestedDefault}]: ");
            }
            else
            {
                stdout.Write("Antigravity SDLC bundle path (optional, e.g. ~/.gemini; Enter for built-in pack, 'none' to skip): ");
            }

            var line = stdin.ReadLine();
            if (line is null)
            {
                // EOF on truncated/non-interactive stdin: preserve existing setting without failing
                return (existing, existingUseBuiltIn);
            }

            var trimmed = StripSurroundingQuotes(line.Trim());
            if (string.IsNullOrEmpty(trimmed))
            {
                if (suggestedDefault is null)
                {
                    return (null, existingUseBuiltIn ?? true);
                }

                if (!TryValidateSdlcBundleInput(
                    suggestedDefault,
                    homeDirOverride,
                    out var defaultValidated,
                    out var defaultWarning,
                    out var defaultError))
                {
                    stderr.WriteLine(defaultError);
                    suggestedDefault = null;
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(defaultWarning))
                {
                    stdout.WriteLine(defaultWarning);
                }

                stdout.WriteLine($"Configured SDLC bundle: {defaultValidated}");
                return (defaultValidated, existingUseBuiltIn);
            }

            if (string.Equals(trimmed, "builtin", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "built-in", StringComparison.OrdinalIgnoreCase))
            {
                stdout.WriteLine("Configured SDLC pack: built-in embedded pack.");
                return (null, true);
            }

            if (string.Equals(trimmed, "none", StringComparison.OrdinalIgnoreCase))
            {
                stdout.WriteLine("SDLC bundle skipped (SilentSkip).");
                return (null, false);
            }

            if (!TryValidateSdlcBundleInput(
                trimmed,
                homeDirOverride,
                out var validated,
                out var warning,
                out var error))
            {
                stderr.WriteLine(error);
                continue;
            }

            if (!string.IsNullOrWhiteSpace(warning))
            {
                stdout.WriteLine(warning);
            }

            stdout.WriteLine($"Configured SDLC bundle: {validated}");
            return (validated, existingUseBuiltIn);
        }

        return (existing, existingUseBuiltIn);
    }

    private static bool TryValidateSdlcBundleInput(
        string rawPath,
        string? homeDirOverride,
        out string? normalizedStoredPath,
        out string? warning,
        out string error)
    {
        var result = SdlcBundleLayoutResolver.ValidateBundleInput(
            rawPath,
            allowRelativePaths: true,
            homeDirectoryOverride: homeDirOverride);

        normalizedStoredPath = result.NormalizedStoredPath;
        warning = result.Warning;
        error = result.Error ?? string.Empty;
        return result.IsValid;
    }

    private static bool TryValidateWorkspaceInput(
        string rawAlias,
        string rawPath,
        IWorkspacePathGuard pathGuard,
        out WorkspaceSeedOptions workspace,
        out string error)
    {
        workspace = new WorkspaceSeedOptions();
        error = string.Empty;

        var alias = rawAlias.Trim().ToLowerInvariant();
        if (!WorkspaceAliasRegex().IsMatch(alias))
        {
            error = $"Invalid workspace alias '{rawAlias}'. Must match ^[a-z0-9][a-z0-9-]{{1,31}}$.";
            return false;
        }

        var cleanedPath = StripSurroundingQuotes(rawPath.Trim());
        var guard = pathGuard.ValidateWorkspaceRootPath(cleanedPath);
        if (!guard.IsAllowed)
        {
            error = $"Workspace path rejected ({guard.Error?.ErrorCode}): {guard.Error?.Message}";
            return false;
        }

        var resolvedPath = guard.ResolvedFullPath ?? Path.GetFullPath(cleanedPath);
        if (!Directory.Exists(resolvedPath))
        {
            error = $"Workspace directory does not exist: '{resolvedPath}'.";
            return false;
        }

        workspace = new WorkspaceSeedOptions
        {
            Alias = alias,
            RootPath = resolvedPath,
            Enabled = true,
            Policy = "AskApprove",
            AutoApproveOverride = "FollowGlobal",
            ProtectedBranches = [.. WorkspaceSeedOptions.DefaultProtectedBranches]
        };
        return true;
    }

    private static void UpsertWorkspaceSeed(HaspraOptions config, WorkspaceSeedOptions seed)
    {
        config.Workspaces ??= [];
        var existingIdx = config.Workspaces.FindIndex(
            w => string.Equals(w.Alias, seed.Alias, StringComparison.OrdinalIgnoreCase));
        if (existingIdx >= 0)
        {
            config.Workspaces[existingIdx].Alias = seed.Alias;
            config.Workspaces[existingIdx].RootPath = seed.RootPath;
        }
        else
        {
            config.Workspaces.Add(seed);
        }
    }

    private static async Task SyncWorkspaceToDatabaseIfAvailableAsync(
        IHaspraPathProvider pathProvider,
        WorkspaceSeedOptions workspace,
        IDbContextFactory<HaspraDbContext> dbContextFactory,
        DbFirstSchemaInitializer? dbInitializer,
        CancellationToken ct)
    {
        if (!File.Exists(pathProvider.DatabaseFilePath))
        {
            if (dbInitializer is null)
            {
                return;
            }

            await dbInitializer.InitializeAsync(ct).ConfigureAwait(false);
        }
        else if (dbInitializer is not null)
        {
            await dbInitializer.InitializeAsync(ct).ConfigureAwait(false);
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var normalizedAlias = workspace.Alias.ToLowerInvariant();
        var exists = await db.Workspaces
            .AsNoTracking()
            .AnyAsync(w => w.Alias.ToLower() == normalizedAlias, ct)
            .ConfigureAwait(false);

        if (exists)
        {
            return;
        }

        var now = DateTime.UtcNow.ToString("O");
        db.Workspaces.Add(new WorkspaceEntity
        {
            Alias = workspace.Alias,
            RootPath = workspace.RootPath,
            Enabled = workspace.Enabled,
            Policy = workspace.Policy,
            AutoApproveOverride = workspace.AutoApproveOverride,
            ProtectedBranchesJson = JsonSerializer.Serialize(
                workspace.ProtectedBranches.Count > 0
                    ? workspace.ProtectedBranches
                    : WorkspaceSeedOptions.DefaultProtectedBranches),
            CreatedUtc = now,
            UpdatedUtc = now
        });

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    private static void EnsureAllowedHosts(HaspraOptions config, string? publicHost)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();

        void AddHost(string? h)
        {
            if (string.IsNullOrWhiteSpace(h)) return;
            var trimmed = h.Trim();
            if (seen.Add(trimmed))
            {
                result.Add(trimmed);
            }
        }

        AddHost("127.0.0.1");
        AddHost("localhost");

        if (config.AllowedHosts is not null)
        {
            foreach (var existing in config.AllowedHosts)
            {
                AddHost(existing);
            }
        }

        AddHost(publicHost);
        config.AllowedHosts = result;
    }

    private static string StripSurroundingQuotes(string value)
    {
        if (value.Length >= 2 &&
            ((value.StartsWith('"') && value.EndsWith('"')) ||
             (value.StartsWith('\'') && value.EndsWith('\''))))
        {
            return value[1..^1].Trim();
        }

        return value;
    }

    private static bool ContainsControlChars(string value) =>
        value.Any(ch => char.IsControl(ch));

    private static bool TryParseArgs(string[] args, out ParsedArgs parsed, out string error)
    {
        parsed = new ParsedArgs();
        error = string.Empty;

        var startIndex = args.Length > 0 && string.Equals(args[0].Trim(), "setup", StringComparison.OrdinalIgnoreCase)
            ? 1
            : 0;

        for (var i = startIndex; i < args.Length; i++)
        {
            var arg = args[i].Trim();
            if (arg is "--help" or "-h")
            {
                parsed.ShowHelp = true;
                return true;
            }

            if (string.Equals(arg, "--non-interactive", StringComparison.OrdinalIgnoreCase))
            {
                parsed.NonInteractive = true;
                continue;
            }

            if (string.Equals(arg, "--write-cloudflared-config", StringComparison.OrdinalIgnoreCase))
            {
                parsed.WriteCloudflaredConfig = true;
                continue;
            }

            if (string.Equals(arg, "--skip-cloudflared-config", StringComparison.OrdinalIgnoreCase))
            {
                parsed.WriteCloudflaredConfig = false;
                continue;
            }

            if (TryReadOptionValue(args, ref i, "--domain", out var domainVal) ||
                TryReadOptionValue(args, ref i, "--public-host", out domainVal))
            {
                parsed.Domain = domainVal;
                continue;
            }

            if (TryReadOptionValue(args, ref i, "--proxy", out var proxyVal))
            {
                parsed.Proxy = proxyVal;
                continue;
            }

            if (TryReadOptionValue(args, ref i, "--tunnel-uuid", out var tunnelVal))
            {
                parsed.TunnelUuid = tunnelVal;
                continue;
            }

            if (TryReadOptionValue(args, ref i, "--workspace-alias", out var aliasVal))
            {
                parsed.WorkspaceAlias = aliasVal;
                continue;
            }

            if (TryReadOptionValue(args, ref i, "--workspace-path", out var pathVal))
            {
                parsed.WorkspacePath = pathVal;
                continue;
            }

            if (TryReadOptionValue(args, ref i, "--sdlc-bundle", out var sdlcBundleVal))
            {
                parsed.SdlcBundle = sdlcBundleVal;
                continue;
            }

            error = $"Unknown or incomplete option for 'setup': '{arg}'.";
            return false;
        }

        return true;
    }

    private static bool TryReadOptionValue(string[] args, ref int index, string optionName, out string? value)
    {
        var current = args[index].Trim();
        if (string.Equals(current, optionName, StringComparison.OrdinalIgnoreCase))
        {
            if (index + 1 >= args.Length)
            {
                value = null;
                return false;
            }

            value = args[++index].Trim();
            return true;
        }

        var prefix = optionName + "=";
        if (current.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            value = current[prefix.Length..].Trim();
            return true;
        }

        value = null;
        return false;
    }

    private static void WriteUsage(TextWriter writer)
    {
        writer.WriteLine("Usage: haspra setup [options]");
        writer.WriteLine("Options:");
        writer.WriteLine("  --non-interactive                Run without interactive prompts");
        writer.WriteLine("  --domain <host>                  Public HTTPS hostname (e.g. haspra.example.com)");
        writer.WriteLine("  --proxy <mode>                   cloudflare-named | cloudflare-quick | caddy");
        writer.WriteLine("  --tunnel-uuid <uuid>             Cloudflare Named Tunnel UUID");
        writer.WriteLine("  --write-cloudflared-config       Write ~/.cloudflared/config.yml (default in named mode)");
        writer.WriteLine("  --skip-cloudflared-config        Do not write ~/.cloudflared/config.yml");
        writer.WriteLine("  --workspace-alias <alias>        Initial workspace alias");
        writer.WriteLine("  --workspace-path <path>          Initial workspace root directory");
        writer.WriteLine("  --sdlc-bundle <path|none>        Optional Antigravity SDLC bundle path (e.g. ~/.gemini) or 'none'");
    }
}
