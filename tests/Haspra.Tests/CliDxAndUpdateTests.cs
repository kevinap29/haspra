using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Haspra.Core;
using Haspra.Core.Common;
using Haspra.Core.Data;
using Haspra.Host.Cli;
using Haspra.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Haspra.Tests;

public sealed class CliDxAndUpdateTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _dataDir;
    private readonly string _workspaceDir;
    private readonly string _cloudflaredDir;
    private readonly HaspraPathProvider _paths;
    private readonly ISecretProtector _protector;

    public CliDxAndUpdateTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "haspra-cli-dx-" + Guid.NewGuid().ToString("N")[..10]);
        _dataDir = Path.Combine(_tempRoot, "data");
        _workspaceDir = Path.Combine(_tempRoot, "workspace");
        _cloudflaredDir = Path.Combine(_tempRoot, "cloudflared");

        Directory.CreateDirectory(_dataDir);
        Directory.CreateDirectory(_workspaceDir);
        Directory.CreateDirectory(_cloudflaredDir);

        _paths = new HaspraPathProvider(_dataDir);
        _protector = OperatingSystem.IsWindows()
            ? new WindowsDpapiSecretProtector()
            : new UnixFileModeSecretProtector();
    }

    private BearerTokenAuthService CreateAuthService() =>
        new(_paths, _protector, Options.Create(new HaspraOptions()), NullLogger<BearerTokenAuthService>.Instance);

    [Fact]
    public async Task HaspraVersion_ParsesAndComparesSemVer_AndCliPrintsVersionAndHelp()
    {
        // Normalization rules
        Assert.Equal("1.0.0", HaspraVersion.NormalizeVersion(null));
        Assert.Equal("1.0.0", HaspraVersion.NormalizeVersion(""));
        Assert.Equal("1.0.0", HaspraVersion.NormalizeVersion("0.0.0"));
        Assert.Equal("0.3.2", HaspraVersion.NormalizeVersion("v0.3.2+abc123def"));
        Assert.Equal("1.2.3-rc.1", HaspraVersion.NormalizeVersion("V1.2.3-rc.1+build.42"));
        Assert.Equal($"v{HaspraVersion.Current}", HaspraVersion.DisplayVersion);

        // SemVer parsing & comparison
        Assert.True(HaspraVersion.TryParseSemVer("v0.3.2", out var v032));
        Assert.True(HaspraVersion.TryParseSemVer("1.0.0-rc.1", out var rc1));
        Assert.True(HaspraVersion.TryParseSemVer("1.0.0-rc.2", out var rc2));
        Assert.True(HaspraVersion.TryParseSemVer("1.0.0-rc.10", out var rc10));
        Assert.True(HaspraVersion.TryParseSemVer("1.0.0", out var stable100));
        Assert.True(HaspraVersion.TryParseSemVer("1.0.0+sha256abc", out var stableWithMeta));

        Assert.True(v032 < rc1);
        Assert.True(rc1 < rc2);
        Assert.True(rc2 < rc10);
        Assert.True(rc10 < stable100);
        Assert.Equal(0, stable100.CompareTo(stableWithMeta));

        // Invalid SemVer inputs rejected
        Assert.False(HaspraVersion.TryParseSemVer("", out _));
        Assert.False(HaspraVersion.TryParseSemVer("not-a-version", out _));
        Assert.False(HaspraVersion.TryParseSemVer("1.2", out _));
        Assert.False(HaspraVersion.TryParseSemVer("-1.0.0", out _));
        Assert.False(HaspraVersion.TryParseSemVer("1.0.0-", out _));
        Assert.False(HaspraVersion.TryParseSemVer("1.0.0-rc..1", out _));

        // CLI --version / -v / version and --help / -h / help
        var svc = CreateAuthService();
        var guard = new WorkspacePathGuard(_paths);

        foreach (var flag in new[] { "--version", "-v", "version" })
        {
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var exit = await CliCommandHandler.TryHandleAsync(
                [flag], _paths, svc, guard, Options.Create(new HaspraOptions()), CancellationToken.None, stdout, stderr);

            Assert.Equal(0, exit);
            Assert.Contains(HaspraVersion.DisplayVersion, stdout.ToString(), StringComparison.Ordinal);
            Assert.Equal(string.Empty, stderr.ToString());
        }

        foreach (var flag in new[] { "--help", "-h", "help" })
        {
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var exit = await CliCommandHandler.TryHandleAsync(
                [flag], _paths, svc, guard, Options.Create(new HaspraOptions()), CancellationToken.None, stdout, stderr);

            Assert.Equal(0, exit);
            var help = stdout.ToString();
            Assert.Contains("setup", help, StringComparison.Ordinal);
            Assert.Contains("haspra service <install|uninstall|restart|status>", help, StringComparison.Ordinal);
            Assert.Contains("update", help, StringComparison.Ordinal);
            Assert.Contains("--no-restart", help, StringComparison.Ordinal);
            Assert.Contains("check-config", help, StringComparison.Ordinal);
            Assert.Contains("token rotate", help, StringComparison.Ordinal);
            Assert.Equal(string.Empty, stderr.ToString());
        }
    }

    [Fact]
    public async Task SetupWizard_CloudflareNamedTunnel_WritesConfigJson_CloudflaredYml_AndInitialWorkspace()
    {
        var tunnelUuid = "11111111-2222-3333-4444-555555555555";
        var credJsonPath = Path.Combine(_cloudflaredDir, $"{tunnelUuid}.json");
        await File.WriteAllTextAsync(credJsonPath, """{"AccountTag":"demo","TunnelSecret":"demo","TunnelID":"11111111-2222-3333-4444-555555555555"}""");

        // Wire real SQLite DB factory + DbFirstSchemaInitializer to verify SQLite workspace sync
        var services = new ServiceCollection();
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Warning));
        services.Configure<HaspraOptions>(_ => { });
        services.AddHaspraSecurity(overrideDataDir: _dataDir);
        services.AddHaspraCore();
        await using var sp = services.BuildServiceProvider();

        var pathProvider = sp.GetRequiredService<IHaspraPathProvider>();
        var authService = sp.GetRequiredService<IBearerTokenAuthService>();
        var pathGuard = sp.GetRequiredService<IWorkspacePathGuard>();
        var dbFactory = sp.GetRequiredService<IDbContextFactory<HaspraDbContext>>();
        var dbInit = sp.GetRequiredService<DbFirstSchemaInitializer>();

        // Interactive answers:
        // 1. Public HTTPS hostname (intentionally includes https:// and /mcp to verify normalization)
        // 2. Proxy mode: 1 (Cloudflare Named Tunnel)
        // 3. Tunnel UUID: Enter (accepts auto-detected UUID)
        // 4. Write config.yml: y
        // 5. Workspace alias: my-repo
        // 6. Workspace path: _workspaceDir
        var simulatedInput = string.Join(
            Environment.NewLine,
            "https://haspra.example.com/mcp",
            "1",
            "",
            "y",
            "my-repo",
            _workspaceDir) + Environment.NewLine;

        using var stdin = new StringReader(simulatedInput);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exit = await SetupWizardCommand.ExecuteAsync(
            ["setup"],
            pathProvider,
            authService,
            pathGuard,
            stdin: stdin,
            stdout: stdout,
            stderr: stderr,
            cloudflaredDirOverride: _cloudflaredDir,
            dbContextFactory: dbFactory,
            dbInitializer: dbInit,
            ct: CancellationToken.None);

        Assert.Equal(0, exit);
        Assert.Equal(string.Empty, stderr.ToString());

        // Verify config.json exists, is UTF-8 without BOM, and has expected values
        Assert.True(File.Exists(pathProvider.ConfigFilePath));
        var configRawBytes = await File.ReadAllBytesAsync(pathProvider.ConfigFilePath);
        Assert.False(HasUtf8Bom(configRawBytes), "config.json must be UTF-8 without BOM.");

        var savedConfig = JsonSerializer.Deserialize<HaspraOptions>(
            Encoding.UTF8.GetString(configRawBytes),
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.NotNull(savedConfig);
        Assert.Equal("https://haspra.example.com/mcp", savedConfig.PublicMcpUrl);
        Assert.True(savedConfig.TrustCloudflareHeaders);
        Assert.Contains("127.0.0.1", savedConfig.AllowedHosts);
        Assert.Contains("localhost", savedConfig.AllowedHosts);
        Assert.Contains("haspra.example.com", savedConfig.AllowedHosts);
        var ws = Assert.Single(savedConfig.Workspaces);
        Assert.Equal("my-repo", ws.Alias);

        // Verify ~/.cloudflared/config.yml exists, is UTF-8 without BOM, and has exact tunnel settings
        var configYmlPath = Path.Combine(_cloudflaredDir, "config.yml");
        Assert.True(File.Exists(configYmlPath));
        var ymlBytes = await File.ReadAllBytesAsync(configYmlPath);
        Assert.False(HasUtf8Bom(ymlBytes), "cloudflared config.yml must be UTF-8 without BOM.");
        var ymlText = Encoding.UTF8.GetString(ymlBytes);
        Assert.Contains($"tunnel: {tunnelUuid}", ymlText, StringComparison.Ordinal);
        var expectedQuotedCred = "'" + Path.GetFullPath(credJsonPath).Replace("'", "''", StringComparison.Ordinal) + "'";
        Assert.Contains($"credentials-file: {expectedQuotedCred}", ymlText, StringComparison.Ordinal);
        Assert.Contains("hostname: haspra.example.com", ymlText, StringComparison.Ordinal);
        Assert.Contains("service: http://127.0.0.1:5100", ymlText, StringComparison.Ordinal);
        Assert.Contains("keepAliveTimeout: 120s", ymlText, StringComparison.Ordinal);
        Assert.Contains("connectTimeout: 15s", ymlText, StringComparison.Ordinal);
        Assert.Contains("http_status:404", ymlText, StringComparison.Ordinal);

        // Verify SQLite workspaces table also received the initial workspace
        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            var dbWs = await db.Workspaces.AsNoTracking().SingleOrDefaultAsync(w => w.Alias == "my-repo");
            Assert.NotNull(dbWs);
            Assert.Equal(ws.RootPath, dbWs.RootPath);
        }

        // Verify first-run secrets printed once
        var firstOut = stdout.ToString();
        Assert.Contains("haspra_live_", firstOut, StringComparison.Ordinal);
        Assert.Contains("haspra service install", firstOut, StringComparison.Ordinal);

        // Re-running setup when secrets already exist must NOT print raw secrets
        var secondInput = string.Join(Environment.NewLine, "", "1", "", "n", "") + Environment.NewLine;
        using var stdin2 = new StringReader(secondInput);
        using var stdout2 = new StringWriter();
        using var stderr2 = new StringWriter();

        var exit2 = await SetupWizardCommand.ExecuteAsync(
            ["setup"],
            pathProvider,
            authService,
            pathGuard,
            stdin: stdin2,
            stdout: stdout2,
            stderr: stderr2,
            cloudflaredDirOverride: _cloudflaredDir,
            ct: CancellationToken.None);

        Assert.Equal(0, exit2);
        var secondOut = stdout2.ToString();
        Assert.DoesNotContain("haspra_live_", secondOut, StringComparison.Ordinal);
        Assert.DoesNotContain("haspra_secret_", secondOut, StringComparison.Ordinal);
        Assert.Contains("OAuth Client ID", secondOut, StringComparison.Ordinal);
        Assert.Contains("PAT Fingerprint", secondOut, StringComparison.Ordinal);

        // Non-interactive mode with braced --tunnel-uuid normalizes to dashed UUID (no YAML flow mapping braces)
        var nonInteractiveCloudflaredDir = Path.Combine(_tempRoot, "cloudflared-noninteractive");
        using var stdout3 = new StringWriter();
        using var stderr3 = new StringWriter();
        var exit3 = await SetupWizardCommand.ExecuteAsync(
            [
                "setup",
                "--non-interactive",
                "--domain", "ni.haspra.example.com",
                "--proxy", "cloudflare-named",
                "--tunnel-uuid", $"{{{tunnelUuid}}}"
            ],
            pathProvider,
            authService,
            pathGuard,
            stdin: TextReader.Null,
            stdout: stdout3,
            stderr: stderr3,
            cloudflaredDirOverride: nonInteractiveCloudflaredDir,
            ct: CancellationToken.None);

        Assert.Equal(0, exit3);
        Assert.Equal(string.Empty, stderr3.ToString());
        var niYml = await File.ReadAllTextAsync(Path.Combine(nonInteractiveCloudflaredDir, "config.yml"));
        Assert.Contains($"tunnel: {tunnelUuid}\n", niYml, StringComparison.Ordinal);
        Assert.DoesNotContain("{", niYml, StringComparison.Ordinal);
        Assert.DoesNotContain("}", niYml, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SetupWizard_CaddyMode_DisablesCloudflareHeaders_AndRejectsProtectedWorkspacePath()
    {
        var svc = CreateAuthService();
        var guard = new WorkspacePathGuard(_paths);

        var protectedPath = OperatingSystem.IsWindows()
            ? Environment.GetFolderPath(Environment.SpecialFolder.Windows)
            : "/etc";
        var uncPath = @"\\evil-server\share";

        // Interactive flow:
        // 1. Hostname: mcp.caddy-host.dev
        // 2. Proxy mode: 3 (Caddy / Nginx)
        // 3. First workspace attempt: protected OS dir -> rejected
        // 4. Second workspace attempt: UNC path -> rejected
        // 5. Third workspace prompt: empty Enter -> skip
        var simulatedInput = string.Join(
            Environment.NewLine,
            "mcp.caddy-host.dev",
            "3",
            "bad-os-dir",
            protectedPath,
            "bad-unc",
            uncPath,
            "") + Environment.NewLine;

        using var stdin = new StringReader(simulatedInput);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exit = await SetupWizardCommand.ExecuteAsync(
            ["setup"],
            _paths,
            svc,
            guard,
            stdin: stdin,
            stdout: stdout,
            stderr: stderr,
            cloudflaredDirOverride: _cloudflaredDir,
            ct: CancellationToken.None);

        Assert.Equal(0, exit);

        var errText = stderr.ToString();
        Assert.Contains("Workspace path rejected", errText, StringComparison.Ordinal);
        Assert.Contains(HaspraErrorCodes.PathEscape, errText, StringComparison.Ordinal);

        var saved = JsonSerializer.Deserialize<HaspraOptions>(
            await File.ReadAllTextAsync(_paths.ConfigFilePath),
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.NotNull(saved);
        Assert.Equal("https://mcp.caddy-host.dev/mcp", saved.PublicMcpUrl);
        Assert.False(saved.TrustCloudflareHeaders);
        Assert.Empty(saved.Workspaces);
        Assert.False(File.Exists(Path.Combine(_cloudflaredDir, "config.yml")));
    }

    [Fact]
    public async Task SetupWizard_SdlcBundle_AutoDetectsGeminiPortablePath_SupportsNonInteractiveFlags_AndRejectsInvalid()
    {
        var svc = CreateAuthService();
        var guard = new WorkspacePathGuard(_paths);

        var fakeHome = Path.Combine(_tempRoot, "fake-home");
        var layout3Hooks = Path.Combine(fakeHome, ".gemini", "config", "plugins", "antigravity-sdlc", "hooks");
        Directory.CreateDirectory(layout3Hooks);
        await File.WriteAllTextAsync(
            Path.Combine(layout3Hooks, "sdlc-guardrails.mjs"),
            "console.log(JSON.stringify({ decision: 'allow' }));",
            new UTF8Encoding(false));

        // 1. Interactive auto-detect of ~/.gemini (Enter accepts portable "~/.gemini"; warns on missing verify-gate.mjs)
        var interactiveInput = string.Join(
            Environment.NewLine,
            "sdlc.haspra.example.com",
            "3",
            "",
            "") + Environment.NewLine;

        using (var stdin = new StringReader(interactiveInput))
        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            var exit = await SetupWizardCommand.ExecuteAsync(
                ["setup"],
                _paths,
                svc,
                guard,
                stdin: stdin,
                stdout: stdout,
                stderr: stderr,
                cloudflaredDirOverride: _cloudflaredDir,
                ct: CancellationToken.None,
                homeDirOverride: fakeHome);

            Assert.Equal(0, exit);
            Assert.Equal(string.Empty, stderr.ToString());
            var outText = stdout.ToString();
            Assert.Contains("Detected Antigravity SDLC bundle in ~/.gemini", outText, StringComparison.Ordinal);
            Assert.Contains("WARNING:", outText, StringComparison.Ordinal);
            Assert.Contains("verify-gate.mjs", outText, StringComparison.Ordinal);
        }

        var saved1 = JsonSerializer.Deserialize<HaspraOptions>(
            await File.ReadAllTextAsync(_paths.ConfigFilePath),
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.NotNull(saved1);
        Assert.Equal("~/.gemini", saved1.SdlcBundlePath);

        // 2. Non-interactive --sdlc-bundle none clears SdlcBundlePath to null
        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            var exit = await SetupWizardCommand.ExecuteAsync(
                ["setup", "--non-interactive", "--proxy", "caddy", "--sdlc-bundle", "none"],
                _paths,
                svc,
                guard,
                stdin: TextReader.Null,
                stdout: stdout,
                stderr: stderr,
                cloudflaredDirOverride: _cloudflaredDir,
                ct: CancellationToken.None,
                homeDirOverride: fakeHome);

            Assert.Equal(0, exit);
            Assert.Equal(string.Empty, stderr.ToString());
        }

        var saved2 = JsonSerializer.Deserialize<HaspraOptions>(
            await File.ReadAllTextAsync(_paths.ConfigFilePath),
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.NotNull(saved2);
        Assert.Null(saved2.SdlcBundlePath);

        // 3. Complete Layout 3 + non-interactive --sdlc-bundle ~/.gemini -> exit 0, zero warnings, stores "~/.gemini"
        var layout3Scripts = Path.Combine(fakeHome, ".gemini", "config", "plugins", "antigravity-sdlc", "scripts");
        Directory.CreateDirectory(layout3Scripts);
        await File.WriteAllTextAsync(
            Path.Combine(layout3Scripts, "verify-gate.mjs"),
            "console.log('PASS');",
            new UTF8Encoding(false));

        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            var exit = await SetupWizardCommand.ExecuteAsync(
                ["setup", "--non-interactive", "--proxy", "caddy", "--sdlc-bundle", "~/.gemini"],
                _paths,
                svc,
                guard,
                stdin: TextReader.Null,
                stdout: stdout,
                stderr: stderr,
                cloudflaredDirOverride: _cloudflaredDir,
                ct: CancellationToken.None,
                homeDirOverride: fakeHome);

            Assert.Equal(0, exit);
            Assert.Equal(string.Empty, stderr.ToString());
            Assert.DoesNotContain("WARNING:", stdout.ToString(), StringComparison.Ordinal);
        }

        var saved3 = JsonSerializer.Deserialize<HaspraOptions>(
            await File.ReadAllTextAsync(_paths.ConfigFilePath),
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.NotNull(saved3);
        Assert.Equal("~/.gemini", saved3.SdlcBundlePath);

        // 4. Invalid --sdlc-bundle (missing dir and dir missing sdlc-guardrails.mjs) -> exit 1 without clobbering config
        var missingDir = Path.Combine(_tempRoot, "no-such-sdlc");
        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            var exit = await SetupWizardCommand.ExecuteAsync(
                ["setup", "--non-interactive", "--proxy", "caddy", "--sdlc-bundle", missingDir],
                _paths,
                svc,
                guard,
                stdin: TextReader.Null,
                stdout: stdout,
                stderr: stderr,
                cloudflaredDirOverride: _cloudflaredDir,
                ct: CancellationToken.None,
                homeDirOverride: fakeHome);

            Assert.Equal(1, exit);
            Assert.Contains("does not exist", stderr.ToString(), StringComparison.Ordinal);
        }

        var incompleteDir = Path.Combine(_tempRoot, "incomplete-sdlc");
        Directory.CreateDirectory(incompleteDir);
        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            var exit = await SetupWizardCommand.ExecuteAsync(
                ["setup", "--non-interactive", "--proxy", "caddy", "--sdlc-bundle", incompleteDir],
                _paths,
                svc,
                guard,
                stdin: TextReader.Null,
                stdout: stdout,
                stderr: stderr,
                cloudflaredDirOverride: _cloudflaredDir,
                ct: CancellationToken.None,
                homeDirOverride: fakeHome);

            Assert.Equal(1, exit);
            Assert.Contains("hooks/sdlc-guardrails.mjs", stderr.ToString(), StringComparison.Ordinal);
        }

        // Previous valid config.json remained intact after rejected runs
        var savedAfterRejected = JsonSerializer.Deserialize<HaspraOptions>(
            await File.ReadAllTextAsync(_paths.ConfigFilePath),
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.NotNull(savedAfterRejected);
        Assert.Equal("~/.gemini", savedAfterRejected.SdlcBundlePath);

        // 5. CWD-relative non-tilde --sdlc-bundle stores canonical absolute path (not "./...") while "~/.gemini" stays portable
        var relDirName = "haspra-rel-sdlc-" + Guid.NewGuid().ToString("N")[..8];
        var absRelBundleDir = Path.Combine(Environment.CurrentDirectory, relDirName);
        try
        {
            var relHooksDir = Path.Combine(absRelBundleDir, "hooks");
            var relScriptsDir = Path.Combine(absRelBundleDir, "scripts");
            Directory.CreateDirectory(relHooksDir);
            Directory.CreateDirectory(relScriptsDir);
            await File.WriteAllTextAsync(
                Path.Combine(relHooksDir, "sdlc-guardrails.mjs"),
                "console.log(JSON.stringify({ decision: 'allow' }));",
                new UTF8Encoding(false));
            await File.WriteAllTextAsync(
                Path.Combine(relScriptsDir, "verify-gate.mjs"),
                "console.log('PASS');",
                new UTF8Encoding(false));

            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var exit = await SetupWizardCommand.ExecuteAsync(
                ["setup", "--non-interactive", "--proxy", "caddy", "--sdlc-bundle", $"./{relDirName}"],
                _paths,
                svc,
                guard,
                stdin: TextReader.Null,
                stdout: stdout,
                stderr: stderr,
                cloudflaredDirOverride: _cloudflaredDir,
                ct: CancellationToken.None,
                homeDirOverride: fakeHome);

            Assert.Equal(0, exit);
            Assert.Equal(string.Empty, stderr.ToString());

            var savedRel = JsonSerializer.Deserialize<HaspraOptions>(
                await File.ReadAllTextAsync(_paths.ConfigFilePath),
                new JsonSerializerOptions(JsonSerializerDefaults.Web));
            Assert.NotNull(savedRel);
            Assert.NotNull(savedRel.SdlcBundlePath);
            Assert.True(Path.IsPathRooted(savedRel.SdlcBundlePath));
            Assert.Equal(Path.GetFullPath(absRelBundleDir), savedRel.SdlcBundlePath);
        }
        finally
        {
            try { if (Directory.Exists(absRelBundleDir)) Directory.Delete(absRelBundleDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task ServiceManager_DryRun_GeneratesValidWindowsTaskXml_LinuxSystemd_AndMacOsPlist()
    {
        // 1. Direct generator validation: Windows Task XML (UTF-16 declaration matching UTF-16LE bytes for schtasks/MSXML6 + UserId in LogonTrigger & Principal)
        var winXml = ServiceManagerCommand.BuildWindowsTaskXml(
            @"C:\Users\dev\AppData\Local\Haspra\bin\haspra.exe",
            string.Empty,
            "Haspra Daemon",
            @"C:\Users\dev\AppData\Local\Haspra\bin",
            userId: @"WORKSTATION\dev");
        Assert.Contains("encoding=\"utf-16\"", winXml, StringComparison.OrdinalIgnoreCase);
        XDocument winDoc;
        using (var winStream = new MemoryStream(Encoding.Unicode.GetBytes(winXml)))
        {
            winDoc = XDocument.Load(winStream);
        }
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        Assert.Equal("1.2", winDoc.Root?.Attribute("version")?.Value);
        var logonTrigger = Assert.Single(winDoc.Descendants(ns + "LogonTrigger"));
        var logonElements = logonTrigger.Elements().Select(e => e.Name.LocalName).ToArray();
        Assert.Equal(["Enabled", "UserId"], logonElements);
        Assert.Equal(@"WORKSTATION\dev", logonTrigger.Element(ns + "UserId")?.Value);

        var principal = Assert.Single(winDoc.Descendants(ns + "Principal"));
        Assert.Equal("Author", principal.Attribute("id")?.Value);
        var principalElements = principal.Elements().Select(e => e.Name.LocalName).ToArray();
        Assert.Equal(["UserId", "LogonType", "RunLevel"], principalElements);
        Assert.Equal(@"WORKSTATION\dev", principal.Element(ns + "UserId")?.Value);
        Assert.Equal("LeastPrivilege", principal.Element(ns + "RunLevel")?.Value);
        Assert.Equal("true", winDoc.Descendants(ns + "Hidden").Single().Value);
        var execCommand = Assert.Single(winDoc.Descendants(ns + "Command"));
        var execArguments = Assert.Single(winDoc.Descendants(ns + "Arguments"));
        Assert.Equal(ServiceManagerCommand.WindowsHeadlessHostCommand, execCommand.Value);
        Assert.Equal("--headless \"C:\\Users\\dev\\AppData\\Local\\Haspra\\bin\\haspra.exe\"", execArguments.Value);
        Assert.DoesNotContain("<Command>conhost.exe</Command>", winXml, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("false", winDoc.Descendants(ns + "DisallowStartIfOnBatteries").Single().Value);
        Assert.Equal("false", winDoc.Descendants(ns + "StopIfGoingOnBatteries").Single().Value);
        Assert.Equal("PT0S", winDoc.Descendants(ns + "ExecutionTimeLimit").Single().Value);
        Assert.Equal("PT1M", winDoc.Descendants(ns + "RestartOnFailure").Single().Element(ns + "Interval")?.Value);
        Assert.Equal("3", winDoc.Descendants(ns + "RestartOnFailure").Single().Element(ns + "Count")?.Value);

        // 1b. Direct generator with hiddenConsole: false emits direct <Command> and omits empty <Arguments>
        var directWinXml = ServiceManagerCommand.BuildWindowsTaskXml(
            @"C:\Users\dev\AppData\Local\Haspra\bin\haspra.exe",
            string.Empty,
            "Haspra Daemon Direct",
            @"C:\Users\dev\AppData\Local\Haspra\bin",
            userId: @"WORKSTATION\dev",
            hiddenConsole: false);
        XDocument directWinDoc;
        using (var directStream = new MemoryStream(Encoding.Unicode.GetBytes(directWinXml)))
        {
            directWinDoc = XDocument.Load(directStream);
        }
        Assert.Equal(
            @"C:\Users\dev\AppData\Local\Haspra\bin\haspra.exe",
            Assert.Single(directWinDoc.Descendants(ns + "Command")).Value);
        Assert.Empty(directWinDoc.Descendants(ns + "Arguments"));

        // 1c. Reject double-quote, trailing backslash, and control characters in executablePath (command-line breakout prevention)
        Assert.Throws<ArgumentException>(() => ServiceManagerCommand.BuildWindowsTaskXml(
            @"C:\Users\dev\bad""quote\haspra.exe",
            string.Empty,
            "Haspra Daemon"));
        Assert.Throws<ArgumentException>(() => ServiceManagerCommand.BuildWindowsTaskXml(
            @"C:\Haspra\",
            string.Empty,
            "Haspra Daemon"));
        Assert.Throws<ArgumentException>(() => ServiceManagerCommand.BuildWindowsTaskXml(
            "C:\\Users\\dev\\bad\nline\\haspra.exe",
            string.Empty,
            "Haspra Daemon"));

        // 2. Direct generator validation: Linux systemd (system vs --user + SUDO_USER resolution)
        Assert.Equal("alice", ServiceManagerCommand.ResolveLinuxSystemRunAsUser("alice", "root"));
        Assert.Equal("fallbackuser", ServiceManagerCommand.ResolveLinuxSystemRunAsUser("root", "fallbackuser"));
        Assert.Equal("fallbackuser", ServiceManagerCommand.ResolveLinuxSystemRunAsUser("bad\nuser", "fallbackuser"));

        var sysUnit = ServiceManagerCommand.BuildSystemdServiceUnit(
            "/usr/local/bin/haspra", null, "Haspra Daemon", "haspra", isUserUnit: false);
        Assert.DoesNotContain("\r\n", sysUnit, StringComparison.Ordinal);
        Assert.Contains("Type=simple\n", sysUnit, StringComparison.Ordinal);
        Assert.Contains("User=haspra\n", sysUnit, StringComparison.Ordinal);
        Assert.Contains("Restart=on-failure\n", sysUnit, StringComparison.Ordinal);
        Assert.Contains("Environment=DOTNET_EnableWriteXorExecute=0\n", sysUnit, StringComparison.Ordinal);
        Assert.Contains("UMask=0077\n", sysUnit, StringComparison.Ordinal);
        Assert.Contains("NoNewPrivileges=true\n", sysUnit, StringComparison.Ordinal);
        Assert.Contains("PrivateTmp=true\n", sysUnit, StringComparison.Ordinal);
        Assert.Contains("WantedBy=multi-user.target\n", sysUnit, StringComparison.Ordinal);

        var userUnit = ServiceManagerCommand.BuildSystemdServiceUnit(
            "/home/dev/.local/bin/haspra", null, "Haspra Daemon", "dev", isUserUnit: true);
        Assert.DoesNotContain("User=", userUnit, StringComparison.Ordinal);
        Assert.DoesNotContain("PrivateTmp=", userUnit, StringComparison.Ordinal);
        Assert.Contains("WantedBy=default.target\n", userUnit, StringComparison.Ordinal);

        // 3. Direct generator validation: macOS LaunchAgent plist (UTF-8 declaration matching UTF-8 bytes)
        var plist = ServiceManagerCommand.BuildMacOsLaunchAgentPlist(
            "com.haspra.daemon", "/Users/dev/.local/bin/haspra", [], "/Users/dev/Library/Logs/Haspra");
        Assert.Contains("encoding=\"utf-8\"", plist, StringComparison.OrdinalIgnoreCase);
        XDocument plistDoc;
        using (var plistStream = new MemoryStream(Encoding.UTF8.GetBytes(plist)))
        {
            plistDoc = XDocument.Load(plistStream);
        }
        Assert.Equal("plist", plistDoc.Root?.Name.LocalName);
        Assert.Contains("<key>RunAtLoad</key>", plist, StringComparison.Ordinal);
        Assert.Contains("<key>KeepAlive</key>", plist, StringComparison.Ordinal);
        Assert.Contains("<string>/Users/dev/.local/bin/haspra</string>", plist, StringComparison.Ordinal);
        Assert.Contains("/Users/dev/Library/Logs/Haspra/com.haspra.daemon.stdout.log", plist, StringComparison.Ordinal);

        // 4. Service CLI 'restart --dry-run' across Windows, Linux (system & --user), and macOS
        using (var svcDryOut = new StringWriter())
        using (var svcDryErr = new StringWriter())
        {
            var svcDryExit = await ServiceManagerCommand.ExecuteAsync(
                ["service", "restart", "--dry-run"],
                svcDryOut,
                svcDryErr,
                CancellationToken.None,
                targetOsOverride: "windows",
                executablePathOverride: @"C:\Haspra\haspra.exe");
            Assert.Equal(0, svcDryExit);
            Assert.Equal(string.Empty, svcDryErr.ToString());
            var outText = svcDryOut.ToString();
            Assert.Contains("schtasks.exe /End /TN HaspraDaemon", outText, StringComparison.Ordinal);
            Assert.Contains("schtasks.exe /Run /TN HaspraDaemon", outText, StringComparison.Ordinal);
        }

        using (var linSysOut = new StringWriter())
        using (var linSysErr = new StringWriter())
        {
            var linSysExit = await ServiceManagerCommand.ExecuteAsync(
                ["service", "restart", "--dry-run"],
                linSysOut,
                linSysErr,
                CancellationToken.None,
                targetOsOverride: "linux",
                executablePathOverride: "/usr/local/bin/haspra");
            Assert.Equal(0, linSysExit);
            Assert.Equal(string.Empty, linSysErr.ToString());
            var outText = linSysOut.ToString();
            Assert.Contains("systemctl restart haspra.service", outText, StringComparison.Ordinal);
            Assert.DoesNotContain("--user", outText, StringComparison.Ordinal);
        }

        using (var linUserOut = new StringWriter())
        using (var linUserErr = new StringWriter())
        {
            var linUserExit = await ServiceManagerCommand.ExecuteAsync(
                ["service", "restart", "--user", "--dry-run"],
                linUserOut,
                linUserErr,
                CancellationToken.None,
                targetOsOverride: "linux",
                executablePathOverride: "/home/dev/.local/bin/haspra");
            Assert.Equal(0, linUserExit);
            Assert.Equal(string.Empty, linUserErr.ToString());
            Assert.Contains("systemctl --user restart haspra.service", linUserOut.ToString(), StringComparison.Ordinal);
        }

        using (var macRestartOut = new StringWriter())
        using (var macRestartErr = new StringWriter())
        {
            var macRestartExit = await ServiceManagerCommand.ExecuteAsync(
                ["service", "restart", "--dry-run"],
                macRestartOut,
                macRestartErr,
                CancellationToken.None,
                targetOsOverride: "macos",
                executablePathOverride: "/Users/dev/.local/bin/haspra");
            Assert.Equal(0, macRestartExit);
            Assert.Equal(string.Empty, macRestartErr.ToString());
            var outText = macRestartOut.ToString();
            Assert.Contains("launchctl unload ", outText, StringComparison.Ordinal);
            Assert.Contains("launchctl load -w ", outText, StringComparison.Ordinal);
            Assert.Contains("com.haspra.daemon.plist", outText, StringComparison.Ordinal);
        }

        // 5. Dry-run CLI execution with --with-tunnel across all 3 OS targets
        using (var outWin = new StringWriter())
        using (var errWin = new StringWriter())
        {
            var exitWin = await ServiceManagerCommand.ExecuteAsync(
                ["service", "install", "--with-tunnel", "haspra-prod-01", "--dry-run"],
                outWin, errWin, CancellationToken.None,
                targetOsOverride: "windows",
                executablePathOverride: @"C:\Haspra\haspra.exe");

            Assert.Equal(0, exitWin);
            Assert.Equal(string.Empty, errWin.ToString());
            var text = outWin.ToString();
            Assert.Contains("HaspraDaemon", text, StringComparison.Ordinal);
            Assert.Contains("HaspraCloudflared", text, StringComparison.Ordinal);
            Assert.Contains(ServiceManagerCommand.WindowsHeadlessHostCommand, text, StringComparison.Ordinal);
            Assert.Contains("--headless \"C:\\Haspra\\haspra.exe\"", text, StringComparison.Ordinal);
            Assert.Contains("--headless \"cloudflared.exe\" tunnel run haspra-prod-01", text, StringComparison.Ordinal);
            Assert.DoesNotContain("<Command>conhost.exe</Command>", text, StringComparison.OrdinalIgnoreCase);
        }

        using (var outLin = new StringWriter())
        using (var errLin = new StringWriter())
        {
            var exitLin = await ServiceManagerCommand.ExecuteAsync(
                ["service", "install", "--with-tunnel", "haspra-prod-01", "--user", "--dry-run"],
                outLin, errLin, CancellationToken.None,
                targetOsOverride: "linux",
                executablePathOverride: "/home/dev/.local/bin/haspra");

            Assert.Equal(0, exitLin);
            Assert.Equal(string.Empty, errLin.ToString());
            var text = outLin.ToString();
            Assert.Contains("haspra.service", text, StringComparison.Ordinal);
            Assert.Contains("haspra-cloudflared.service", text, StringComparison.Ordinal);
            Assert.Contains("WantedBy=default.target", text, StringComparison.Ordinal);
            Assert.Contains("systemctl --user enable --now", text, StringComparison.Ordinal);
        }

        using (var outMac = new StringWriter())
        using (var errMac = new StringWriter())
        {
            var exitMac = await ServiceManagerCommand.ExecuteAsync(
                ["service", "install", "--with-tunnel", "haspra-prod-01", "--dry-run"],
                outMac, errMac, CancellationToken.None,
                targetOsOverride: "macos",
                executablePathOverride: "/Users/dev/.local/bin/haspra");

            Assert.Equal(0, exitMac);
            Assert.Equal(string.Empty, errMac.ToString());
            var text = outMac.ToString();
            Assert.Contains("com.haspra.daemon", text, StringComparison.Ordinal);
            Assert.Contains("com.haspra.cloudflared", text, StringComparison.Ordinal);
            Assert.Contains("launchctl load -w", text, StringComparison.Ordinal);
        }

        // 5. Reject shell, CLI-flag (leading '-'), & XML injection payloads in --with-tunnel
        string[] maliciousTunnels =
        [
            "-metrics",
            "--config=/tmp/evil.yml",
            "tunnel; rm -rf /",
            "tunnel<script>alert(1)</script>",
            "tunnel && calc.exe",
            "tunnel $(whoami)",
            "tunnel with spaces",
            "tunnel\"quote"
        ];
        foreach (var badTunnel in maliciousTunnels)
        {
            using var outBad = new StringWriter();
            using var errBad = new StringWriter();
            var exitBad = await ServiceManagerCommand.ExecuteAsync(
                ["service", "install", $"--with-tunnel={badTunnel}", "--dry-run"],
                outBad, errBad, CancellationToken.None,
                targetOsOverride: "windows",
                executablePathOverride: @"C:\Haspra\haspra.exe");

            Assert.Equal(1, exitBad);
            Assert.Contains("Invalid --with-tunnel", errBad.ToString(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task SelfUpdate_CheckMode_DetectsNewerOrUpToDate_WithoutDownloading()
    {
        var requestedUris = new List<string>();
        var releaseJson = JsonSerializer.Serialize(new
        {
            tag_name = "v0.9.0",
            html_url = "https://github.com/kevinap29/haspra/releases/tag/v0.9.0",
            assets = new[]
            {
                new { name = "haspra-win-x64.zip", browser_download_url = "https://github.com/kevinap29/haspra/releases/download/v0.9.0/haspra-win-x64.zip" },
                new { name = "SHA256SUMS.txt", browser_download_url = "https://github.com/kevinap29/haspra/releases/download/v0.9.0/SHA256SUMS.txt" }
            }
        });

        using var handler = new MockHttpMessageHandler(req =>
        {
            Assert.Null(req.Headers.Authorization);
            requestedUris.Add(req.RequestUri!.AbsoluteUri);
            if (req.RequestUri.AbsoluteUri.EndsWith("/releases/latest", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(releaseJson, Encoding.UTF8, "application/json")
                };
            }

            throw new InvalidOperationException($"Unexpected asset download during --check: {req.RequestUri}");
        });

        // Case 1: Newer version available
        using (var out1 = new StringWriter())
        using (var err1 = new StringWriter())
        {
            var exit1 = await SelfUpdateCommand.ExecuteAsync(
                ["update", "--check"],
                out1, err1, CancellationToken.None,
                httpHandler: handler,
                currentVersionOverride: "0.3.2",
                targetRidOverride: "win-x64",
                githubTokenOverride: "");

            Assert.Equal(0, exit1);
            Assert.Equal(string.Empty, err1.ToString());
            var text1 = out1.ToString();
            Assert.Contains("v0.3.2", text1, StringComparison.Ordinal);
            Assert.Contains("v0.9.0", text1, StringComparison.Ordinal);
            Assert.Contains("Update available", text1, StringComparison.Ordinal);
            Assert.Contains("https://github.com/kevinap29/haspra/releases/tag/v0.9.0", text1, StringComparison.Ordinal);
        }

        // Case 2: Already up to date (check mode)
        using (var out2 = new StringWriter())
        using (var err2 = new StringWriter())
        {
            var exit2 = await SelfUpdateCommand.ExecuteAsync(
                ["update", "--check"],
                out2, err2, CancellationToken.None,
                httpHandler: handler,
                currentVersionOverride: "0.9.0",
                targetRidOverride: "win-x64",
                githubTokenOverride: "");

            Assert.Equal(0, exit2);
            Assert.Contains("up to date", out2.ToString(), StringComparison.OrdinalIgnoreCase);
        }

        // Case 3: Already up to date (non-check mode skips download)
        using (var out3 = new StringWriter())
        using (var err3 = new StringWriter())
        {
            var exit3 = await SelfUpdateCommand.ExecuteAsync(
                ["update"],
                out3, err3, CancellationToken.None,
                httpHandler: handler,
                currentVersionOverride: "1.0.0",
                targetRidOverride: "win-x64",
                githubTokenOverride: "");

            Assert.Equal(0, exit3);
            Assert.Contains("up to date", out3.ToString(), StringComparison.OrdinalIgnoreCase);
        }

        // Only release metadata endpoint was ever queried (never asset or checksum downloads)
        Assert.Equal(3, requestedUris.Count);
        Assert.All(requestedUris, u => Assert.EndsWith("/releases/latest", u, StringComparison.Ordinal));
    }

    [Fact]
    public async Task SelfUpdate_ZipAndTarGz_ValidSha256_AtomicallyReplacesBinary_AndCleansOldBackup()
    {
        var oldBytes = Encoding.UTF8.GetBytes("OLD_HASPRA_BINARY_v0.3.2");
        var newWinBytes = Encoding.UTF8.GetBytes("NEW_HASPRA_WINDOWS_BINARY_v0.9.0");
        var newLinBytes = Encoding.UTF8.GetBytes("NEW_HASPRA_LINUX_BINARY_v0.9.0");

        var zipBytes = CreateZipArchiveBytes(("haspra.exe", newWinBytes));
        var tarGzBytes = CreateTarGzArchiveBytes(("haspra", newLinBytes));

        var zipSha = Convert.ToHexStringLower(SHA256.HashData(zipBytes));
        var tarSha = Convert.ToHexStringLower(SHA256.HashData(tarGzBytes));
        var sumsText = $"{zipSha}  haspra-win-x64.zip\n{tarSha}  haspra-linux-x64.tar.gz\n";

        var releaseJson = JsonSerializer.Serialize(new
        {
            tag_name = "v0.9.0",
            html_url = "https://github.com/kevinap29/haspra/releases/tag/v0.9.0",
            assets = new[]
            {
                new
                {
                    name = "haspra-win-x64.zip",
                    url = "https://api.github.com/repos/kevinap29/haspra/releases/assets/201",
                    browser_download_url = "https://github.com/kevinap29/haspra/releases/download/v0.9.0/haspra-win-x64.zip"
                },
                new
                {
                    name = "haspra-linux-x64.tar.gz",
                    url = "https://api.github.com/repos/kevinap29/haspra/releases/assets/202",
                    browser_download_url = "https://github.com/kevinap29/haspra/releases/download/v0.9.0/haspra-linux-x64.tar.gz"
                },
                new
                {
                    name = "SHA256SUMS.txt",
                    url = "https://api.github.com/repos/kevinap29/haspra/releases/assets/203",
                    browser_download_url = "https://objects.githubusercontent.com/haspra/v0.9.0/SHA256SUMS.txt"
                }
            }
        });

        using var handler = new MockHttpMessageHandler(req =>
        {
            Assert.Null(req.Headers.Authorization);
            var uri = req.RequestUri!.AbsoluteUri;
            if (uri.EndsWith("/releases/latest", StringComparison.Ordinal))
            {
                Assert.Contains(req.Headers.Accept, h => h.MediaType == "application/vnd.github+json");
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(releaseJson, Encoding.UTF8, "application/json")
                };
            }

            // Public unauthenticated downloads must use browser_download_url and never carry GitHub JSON Accept or API version headers
            Assert.DoesNotContain("/releases/assets/", uri, StringComparison.Ordinal);
            Assert.DoesNotContain(req.Headers.Accept, h => h.MediaType == "application/vnd.github+json");
            Assert.False(req.Headers.Contains("X-GitHub-Api-Version"));

            if (uri.EndsWith("haspra-win-x64.zip", StringComparison.Ordinal))
            {
                // Exercise trusted redirect hop: github.com -> release-assets.githubusercontent.com
                if (req.RequestUri.Host == "github.com")
                {
                    var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                    redirect.Headers.Location = new Uri("https://release-assets.githubusercontent.com/dl/haspra-win-x64.zip");
                    return redirect;
                }

                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zipBytes) };
            }

            if (uri.EndsWith("haspra-linux-x64.tar.gz", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(tarGzBytes) };
            }

            if (uri.EndsWith("SHA256SUMS.txt", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(sumsText, Encoding.UTF8, "text/plain") };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        // Case A: Windows .zip update -> atomic swap via .old backup + CleanupStaleBackupBinary
        var targetWinExe = Path.Combine(_tempRoot, "bin-win", "haspra.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(targetWinExe)!);
        await File.WriteAllBytesAsync(targetWinExe, oldBytes);

        using (var outWin = new StringWriter())
        using (var errWin = new StringWriter())
        {
            var exitWin = await SelfUpdateCommand.ExecuteAsync(
                ["update"],
                outWin, errWin, CancellationToken.None,
                httpHandler: handler,
                currentVersionOverride: "0.3.2",
                targetExecutablePathOverride: targetWinExe,
                targetRidOverride: "win-x64",
                githubTokenOverride: "");

            Assert.Equal(0, exitWin);
            Assert.Equal(string.Empty, errWin.ToString());
            Assert.Contains("SHA-256 verified", outWin.ToString(), StringComparison.Ordinal);
            Assert.Equal(newWinBytes, await File.ReadAllBytesAsync(targetWinExe));
            Assert.True(File.Exists(targetWinExe + ".old"));
            Assert.Equal(oldBytes, await File.ReadAllBytesAsync(targetWinExe + ".old"));

            // Startup cleanup removes stale .old backup
            SelfUpdateCommand.CleanupStaleBackupBinary(targetWinExe);
            Assert.False(File.Exists(targetWinExe + ".old"));
        }

        // Case B: Linux .tar.gz update -> atomic replacement
        var targetLinBin = Path.Combine(_tempRoot, "bin-lin", "haspra");
        Directory.CreateDirectory(Path.GetDirectoryName(targetLinBin)!);
        await File.WriteAllBytesAsync(targetLinBin, oldBytes);

        using (var outLin = new StringWriter())
        using (var errLin = new StringWriter())
        {
            var exitLin = await SelfUpdateCommand.ExecuteAsync(
                ["update"],
                outLin, errLin, CancellationToken.None,
                httpHandler: handler,
                currentVersionOverride: "0.3.2",
                targetExecutablePathOverride: targetLinBin,
                targetRidOverride: "linux-x64",
                githubTokenOverride: "");

            Assert.Equal(0, exitLin);
            Assert.Equal(string.Empty, errLin.ToString());
            Assert.Equal(newLinBytes, await File.ReadAllBytesAsync(targetLinBin));
        }
    }

    [Fact]
    public async Task SelfUpdate_SecurityGuards_RejectSha256Mismatch_UntrustedHost_MissingChecksums_AndZipSlip()
    {
        var originalBytes = Encoding.UTF8.GetBytes("ORIGINAL_UNTOUCHED_BINARY");
        var targetWinExe = Path.Combine(_tempRoot, "sec-win", "haspra.exe");
        var targetLinBin = Path.Combine(_tempRoot, "sec-lin", "haspra");
        Directory.CreateDirectory(Path.GetDirectoryName(targetWinExe)!);
        Directory.CreateDirectory(Path.GetDirectoryName(targetLinBin)!);
        await File.WriteAllBytesAsync(targetWinExe, originalBytes);
        await File.WriteAllBytesAsync(targetLinBin, originalBytes);

        var validZip = CreateZipArchiveBytes(("haspra.exe", Encoding.UTF8.GetBytes("TAMPERED_PAYLOAD")));

        // 1. SHA-256 Mismatch
        {
            var badHash = new string('a', 64);
            using var handler = BuildReleaseMockHandler(
                "v0.9.0",
                assetName: "haspra-win-x64.zip",
                assetUrl: "https://github.com/kevinap29/haspra/releases/download/v0.9.0/haspra-win-x64.zip",
                assetBytes: validZip,
                sumsUrl: "https://github.com/kevinap29/haspra/releases/download/v0.9.0/SHA256SUMS.txt",
                sumsText: $"{badHash}  haspra-win-x64.zip\n");

            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var exit = await SelfUpdateCommand.ExecuteAsync(
                ["update"], stdout, stderr, CancellationToken.None,
                httpHandler: handler, currentVersionOverride: "0.3.2",
                targetExecutablePathOverride: targetWinExe, targetRidOverride: "win-x64",
                githubTokenOverride: "");

            Assert.Equal(1, exit);
            Assert.Contains("SHA-256 verification FAILED", stderr.ToString(), StringComparison.Ordinal);
            Assert.Equal(originalBytes, await File.ReadAllBytesAsync(targetWinExe));
        }

        // 2. Untrusted download host (and non-HTTPS)
        foreach (var badUrl in new[]
        {
            "https://evil.example.com/haspra-win-x64.zip",
            "http://github.com/kevinap29/haspra/releases/download/v0.9.0/haspra-win-x64.zip"
        })
        {
            var goodHash = Convert.ToHexStringLower(SHA256.HashData(validZip));
            using var handler = BuildReleaseMockHandler(
                "v0.9.0",
                assetName: "haspra-win-x64.zip",
                assetUrl: badUrl,
                assetBytes: validZip,
                sumsUrl: "https://github.com/kevinap29/haspra/releases/download/v0.9.0/SHA256SUMS.txt",
                sumsText: $"{goodHash}  haspra-win-x64.zip\n");

            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var exit = await SelfUpdateCommand.ExecuteAsync(
                ["update"], stdout, stderr, CancellationToken.None,
                httpHandler: handler, currentVersionOverride: "0.3.2",
                targetExecutablePathOverride: targetWinExe, targetRidOverride: "win-x64",
                githubTokenOverride: "");

            Assert.Equal(1, exit);
            Assert.Contains("untrusted", stderr.ToString(), StringComparison.OrdinalIgnoreCase);
            Assert.Equal(originalBytes, await File.ReadAllBytesAsync(targetWinExe));
        }

        // 3. Untrusted redirect target (open redirect protection)
        {
            var goodHash = Convert.ToHexStringLower(SHA256.HashData(validZip));
            var releaseJson = JsonSerializer.Serialize(new
            {
                tag_name = "v0.9.0",
                assets = new[]
                {
                    new { name = "haspra-win-x64.zip", browser_download_url = "https://github.com/kevinap29/haspra/releases/download/v0.9.0/haspra-win-x64.zip" },
                    new { name = "SHA256SUMS.txt", browser_download_url = "https://github.com/kevinap29/haspra/releases/download/v0.9.0/SHA256SUMS.txt" }
                }
            });
            using var handler = new MockHttpMessageHandler(req =>
            {
                var u = req.RequestUri!.AbsoluteUri;
                if (u.EndsWith("/releases/latest", StringComparison.Ordinal))
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(releaseJson, Encoding.UTF8, "application/json") };
                if (u.EndsWith("SHA256SUMS.txt", StringComparison.Ordinal))
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"{goodHash}  haspra-win-x64.zip\n", Encoding.UTF8, "text/plain") };
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("https://attacker.invalid/evil.zip");
                return redirect;
            });

            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var exit = await SelfUpdateCommand.ExecuteAsync(
                ["update"], stdout, stderr, CancellationToken.None,
                httpHandler: handler, currentVersionOverride: "0.3.2",
                targetExecutablePathOverride: targetWinExe, targetRidOverride: "win-x64",
                githubTokenOverride: "");

            Assert.Equal(1, exit);
            Assert.Contains("untrusted", stderr.ToString(), StringComparison.OrdinalIgnoreCase);
            Assert.Equal(originalBytes, await File.ReadAllBytesAsync(targetWinExe));
        }

        // 4. Missing SHA256SUMS.txt asset (fail-closed)
        {
            using var handler = BuildReleaseMockHandler(
                "v0.9.0",
                assetName: "haspra-win-x64.zip",
                assetUrl: "https://github.com/kevinap29/haspra/releases/download/v0.9.0/haspra-win-x64.zip",
                assetBytes: validZip,
                sumsUrl: null,
                sumsText: null);

            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var exit = await SelfUpdateCommand.ExecuteAsync(
                ["update"], stdout, stderr, CancellationToken.None,
                httpHandler: handler, currentVersionOverride: "0.3.2",
                targetExecutablePathOverride: targetWinExe, targetRidOverride: "win-x64",
                githubTokenOverride: "");

            Assert.Equal(1, exit);
            Assert.Contains("SHA256SUMS.txt", stderr.ToString(), StringComparison.Ordinal);
            Assert.Equal(originalBytes, await File.ReadAllBytesAsync(targetWinExe));
        }

        // 5. Zip-Slip attack inside .zip archive (even with valid SHA-256!)
        {
            var zipSlipArchive = CreateZipArchiveBytes(
                ("haspra.exe", Encoding.UTF8.GetBytes("LEGIT_LOOKING")),
                ("../evil.exe", Encoding.UTF8.GetBytes("PWNED")));
            var zipSlipHash = Convert.ToHexStringLower(SHA256.HashData(zipSlipArchive));

            using var handler = BuildReleaseMockHandler(
                "v0.9.0",
                assetName: "haspra-win-x64.zip",
                assetUrl: "https://github.com/kevinap29/haspra/releases/download/v0.9.0/haspra-win-x64.zip",
                assetBytes: zipSlipArchive,
                sumsUrl: "https://github.com/kevinap29/haspra/releases/download/v0.9.0/SHA256SUMS.txt",
                sumsText: $"{zipSlipHash}  haspra-win-x64.zip\n");

            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var exit = await SelfUpdateCommand.ExecuteAsync(
                ["update"], stdout, stderr, CancellationToken.None,
                httpHandler: handler, currentVersionOverride: "0.3.2",
                targetExecutablePathOverride: targetWinExe, targetRidOverride: "win-x64",
                githubTokenOverride: "");

            Assert.Equal(1, exit);
            Assert.Contains("Zip-Slip", stderr.ToString(), StringComparison.OrdinalIgnoreCase);
            Assert.Equal(originalBytes, await File.ReadAllBytesAsync(targetWinExe));
        }

        // 6. Zip-Slip attack inside .tar.gz archive (trailing malicious entry AFTER valid haspra!)
        {
            var tarSlipArchive = CreateTarGzArchiveBytes(
                ("haspra", Encoding.UTF8.GetBytes("LEGIT_LOOKING")),
                ("../../etc/evil", Encoding.UTF8.GetBytes("PWNED")));
            var tarSlipHash = Convert.ToHexStringLower(SHA256.HashData(tarSlipArchive));

            using var handler = BuildReleaseMockHandler(
                "v0.9.0",
                assetName: "haspra-linux-x64.tar.gz",
                assetUrl: "https://github.com/kevinap29/haspra/releases/download/v0.9.0/haspra-linux-x64.tar.gz",
                assetBytes: tarSlipArchive,
                sumsUrl: "https://github.com/kevinap29/haspra/releases/download/v0.9.0/SHA256SUMS.txt",
                sumsText: $"{tarSlipHash}  haspra-linux-x64.tar.gz\n");

            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var exit = await SelfUpdateCommand.ExecuteAsync(
                ["update"], stdout, stderr, CancellationToken.None,
                httpHandler: handler, currentVersionOverride: "0.3.2",
                targetExecutablePathOverride: targetLinBin, targetRidOverride: "linux-x64",
                githubTokenOverride: "");

            Assert.Equal(1, exit);
            Assert.Contains("Zip-Slip", stderr.ToString(), StringComparison.OrdinalIgnoreCase);
            Assert.Equal(originalBytes, await File.ReadAllBytesAsync(targetLinBin));
        }
    }

    [Fact]
    public async Task SelfUpdate_PrivateRepo_WithGitHubToken_UsesApiAssetUrls_AndStripsAuthorizationOnCdnRedirect()
    {
        const string testToken = "ghp_test_private_token_12345";
        var oldBytes = Encoding.UTF8.GetBytes("OLD_HASPRA_BINARY_v0.3.2");
        var newWinBytes = Encoding.UTF8.GetBytes("NEW_PRIVATE_HASPRA_BINARY_v0.9.0");
        var zipBytes = CreateZipArchiveBytes(("haspra.exe", newWinBytes));
        var zipSha = Convert.ToHexStringLower(SHA256.HashData(zipBytes));
        var sumsText = $"{zipSha}  haspra-win-x64.zip\n";

        var checksumsApiUrl = "https://api.github.com/repos/kevinap29/haspra/releases/assets/101";
        var zipApiUrl = "https://api.github.com/repos/kevinap29/haspra/releases/assets/102";
        var signedChecksumsCdnUrl = "https://objects.githubusercontent.com/signed-checksums?sig=abc";
        var signedArchiveCdnUrl = "https://objects.githubusercontent.com/signed-archive?sig=xyz";

        var releaseJson = JsonSerializer.Serialize(new
        {
            tag_name = "v0.9.0",
            html_url = "https://github.com/kevinap29/haspra/releases/tag/v0.9.0",
            assets = new[]
            {
                new
                {
                    name = "SHA256SUMS.txt",
                    url = checksumsApiUrl,
                    browser_download_url = "https://github.com/kevinap29/haspra/releases/download/v0.9.0/SHA256SUMS.txt"
                },
                new
                {
                    name = "haspra-win-x64.zip",
                    url = zipApiUrl,
                    browser_download_url = "https://github.com/kevinap29/haspra/releases/download/v0.9.0/haspra-win-x64.zip"
                }
            }
        });

        var requestedUris = new List<string>();
        using var handler = new MockHttpMessageHandler(req =>
        {
            var uri = req.RequestUri!.AbsoluteUri;
            requestedUris.Add(uri);

            if (uri.EndsWith("/releases/latest", StringComparison.Ordinal))
            {
                Assert.NotNull(req.Headers.Authorization);
                Assert.Equal("Bearer", req.Headers.Authorization!.Scheme);
                Assert.Equal(testToken, req.Headers.Authorization.Parameter);
                Assert.Contains(req.Headers.Accept, h => h.MediaType == "application/vnd.github+json");
                Assert.True(req.Headers.TryGetValues("X-GitHub-Api-Version", out var versions));
                Assert.Contains("2022-11-28", versions);

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(releaseJson, Encoding.UTF8, "application/json")
                };
            }

            if (string.Equals(uri, checksumsApiUrl, StringComparison.Ordinal))
            {
                Assert.NotNull(req.Headers.Authorization);
                Assert.Equal("Bearer", req.Headers.Authorization!.Scheme);
                Assert.Equal(testToken, req.Headers.Authorization.Parameter);
                Assert.Contains(req.Headers.Accept, h => h.MediaType == "application/octet-stream");
                Assert.True(req.Headers.TryGetValues("X-GitHub-Api-Version", out var versions));
                Assert.Contains("2022-11-28", versions);

                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri(signedChecksumsCdnUrl);
                return redirect;
            }

            if (string.Equals(uri, zipApiUrl, StringComparison.Ordinal))
            {
                Assert.NotNull(req.Headers.Authorization);
                Assert.Equal("Bearer", req.Headers.Authorization!.Scheme);
                Assert.Equal(testToken, req.Headers.Authorization.Parameter);
                Assert.Contains(req.Headers.Accept, h => h.MediaType == "application/octet-stream");
                Assert.True(req.Headers.TryGetValues("X-GitHub-Api-Version", out var versions));
                Assert.Contains("2022-11-28", versions);

                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri(signedArchiveCdnUrl);
                return redirect;
            }

            if (string.Equals(uri, signedChecksumsCdnUrl, StringComparison.Ordinal))
            {
                Assert.Null(req.Headers.Authorization);
                Assert.Empty(req.Headers.Accept);
                Assert.False(req.Headers.Contains("X-GitHub-Api-Version"));

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(sumsText, Encoding.UTF8, "text/plain")
                };
            }

            if (string.Equals(uri, signedArchiveCdnUrl, StringComparison.Ordinal))
            {
                Assert.Null(req.Headers.Authorization);
                Assert.Empty(req.Headers.Accept);
                Assert.False(req.Headers.Contains("X-GitHub-Api-Version"));

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(zipBytes)
                };
            }

            throw new InvalidOperationException($"Unexpected URL requested during private repo update: {uri}");
        });

        var targetWinExe = Path.Combine(_tempRoot, "bin-private-win", "haspra.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(targetWinExe)!);
        await File.WriteAllBytesAsync(targetWinExe, oldBytes);

        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exit = await SelfUpdateCommand.ExecuteAsync(
            ["update"],
            stdout,
            stderr,
            CancellationToken.None,
            httpHandler: handler,
            currentVersionOverride: "0.3.2",
            targetExecutablePathOverride: targetWinExe,
            targetRidOverride: "win-x64",
            githubTokenOverride: testToken);

        Assert.Equal(0, exit);
        Assert.Equal(string.Empty, stderr.ToString());
        var outText = stdout.ToString();
        Assert.Contains("SHA-256 verified", outText, StringComparison.Ordinal);
        Assert.DoesNotContain(testToken, outText, StringComparison.Ordinal);
        Assert.Equal(newWinBytes, await File.ReadAllBytesAsync(targetWinExe));
        Assert.Equal(5, requestedUris.Count);
        Assert.DoesNotContain(requestedUris, u => u.Contains("/releases/download/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SelfUpdate_PrivateRepo_SecurityGuards_RejectUntrustedRedirect_ControlCharToken_AndNeverEchoToken()
    {
        var originalBytes = Encoding.UTF8.GetBytes("ORIGINAL_PRIVATE_UNTOUCHED_BINARY");
        var targetWinExe = Path.Combine(_tempRoot, "sec-private-win", "haspra.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(targetWinExe)!);
        await File.WriteAllBytesAsync(targetWinExe, originalBytes);

        var validZip = CreateZipArchiveBytes(("haspra.exe", Encoding.UTF8.GetBytes("NEW_PAYLOAD")));
        var goodHash = Convert.ToHexStringLower(SHA256.HashData(validZip));
        var checksumsApiUrl = "https://api.github.com/repos/kevinap29/haspra/releases/assets/101";
        var zipApiUrl = "https://api.github.com/repos/kevinap29/haspra/releases/assets/102";

        // 1. Untrusted redirect from api.github.com asset endpoint -> fail closed, evil host NEVER receives a request
        {
            const string token = "ghp_private_redirect_guard_token";
            var evilHostContacted = false;
            var releaseJson = JsonSerializer.Serialize(new
            {
                tag_name = "v0.9.0",
                assets = new[]
                {
                    new { name = "SHA256SUMS.txt", url = checksumsApiUrl, browser_download_url = "https://github.com/kevinap29/haspra/releases/download/v0.9.0/SHA256SUMS.txt" },
                    new { name = "haspra-win-x64.zip", url = zipApiUrl, browser_download_url = "https://github.com/kevinap29/haspra/releases/download/v0.9.0/haspra-win-x64.zip" }
                }
            });

            using var handler = new MockHttpMessageHandler(req =>
            {
                var uri = req.RequestUri!.AbsoluteUri;
                if (string.Equals(req.RequestUri.Host, "evil.example.com", StringComparison.OrdinalIgnoreCase))
                {
                    evilHostContacted = true;
                    return new HttpResponseMessage(HttpStatusCode.OK);
                }

                if (uri.EndsWith("/releases/latest", StringComparison.Ordinal))
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(releaseJson, Encoding.UTF8, "application/json")
                    };
                }

                if (string.Equals(uri, checksumsApiUrl, StringComparison.Ordinal))
                {
                    var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                    redirect.Headers.Location = new Uri("https://objects.githubusercontent.com/signed-sums");
                    return redirect;
                }

                if (string.Equals(uri, "https://objects.githubusercontent.com/signed-sums", StringComparison.Ordinal))
                {
                    Assert.Null(req.Headers.Authorization);
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent($"{goodHash}  haspra-win-x64.zip\n", Encoding.UTF8, "text/plain")
                    };
                }

                if (string.Equals(uri, zipApiUrl, StringComparison.Ordinal))
                {
                    var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                    redirect.Headers.Location = new Uri("https://evil.example.com/haspra.zip");
                    return redirect;
                }

                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var exit = await SelfUpdateCommand.ExecuteAsync(
                ["update"],
                stdout,
                stderr,
                CancellationToken.None,
                httpHandler: handler,
                currentVersionOverride: "0.3.2",
                targetExecutablePathOverride: targetWinExe,
                targetRidOverride: "win-x64",
                githubTokenOverride: token);

            Assert.Equal(1, exit);
            Assert.False(evilHostContacted);
            var errText = stderr.ToString();
            Assert.Contains("untrusted", errText, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(token, errText, StringComparison.Ordinal);
            Assert.Equal(originalBytes, await File.ReadAllBytesAsync(targetWinExe));
        }

        // 2. Token containing control characters (\r\n or \0) -> fail-closed BEFORE any HTTP call, never echoed
        foreach (var malformedToken in new[] { "ghp_bad\r\nX-Injected: 1", "ghp_bad\0null" })
        {
            var requestCount = 0;
            using var handler = new MockHttpMessageHandler(_ =>
            {
                requestCount++;
                return new HttpResponseMessage(HttpStatusCode.OK);
            });

            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var exit = await SelfUpdateCommand.ExecuteAsync(
                ["update"],
                stdout,
                stderr,
                CancellationToken.None,
                httpHandler: handler,
                currentVersionOverride: "0.3.2",
                targetExecutablePathOverride: targetWinExe,
                targetRidOverride: "win-x64",
                githubTokenOverride: malformedToken);

            Assert.Equal(1, exit);
            Assert.Equal(0, requestCount);
            var errText = stderr.ToString();
            Assert.NotEmpty(errText);
            Assert.DoesNotContain("ghp_bad", errText, StringComparison.Ordinal);
            Assert.DoesNotContain("X-Injected", errText, StringComparison.Ordinal);
            Assert.Equal(string.Empty, stdout.ToString());
        }

        // 3. HTTP 404 without token -> helpful private repo hint with HASPRA_GITHUB_TOKEN & Contents: Read-only
        {
            using var handler = new MockHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));

            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var exit = await SelfUpdateCommand.ExecuteAsync(
                ["update"],
                stdout,
                stderr,
                CancellationToken.None,
                httpHandler: handler,
                currentVersionOverride: "0.3.2",
                targetExecutablePathOverride: targetWinExe,
                targetRidOverride: "win-x64",
                githubTokenOverride: "");

            Assert.Equal(1, exit);
            var errText = stderr.ToString();
            Assert.Contains("HASPRA_GITHUB_TOKEN", errText, StringComparison.Ordinal);
            Assert.Contains("Contents: Read-only", errText, StringComparison.Ordinal);
        }

        // 3b. HTTP 404 WITH token (e.g., fine-grained PAT lacks access to private repo) -> helpful hint, NEVER echo token
        {
            const string unauthorizedRepoToken = "github_pat_404_NO_REPO_ACCESS_SECRET";
            using var handler = new MockHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));

            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var exit = await SelfUpdateCommand.ExecuteAsync(
                ["update"],
                stdout,
                stderr,
                CancellationToken.None,
                httpHandler: handler,
                currentVersionOverride: "0.3.2",
                targetExecutablePathOverride: targetWinExe,
                targetRidOverride: "win-x64",
                githubTokenOverride: unauthorizedRepoToken);

            Assert.Equal(1, exit);
            var errText = stderr.ToString();
            Assert.Contains("Contents: Read-only", errText, StringComparison.Ordinal);
            Assert.Contains("requested release exists", errText, StringComparison.Ordinal);
            Assert.DoesNotContain(unauthorizedRepoToken, errText, StringComparison.Ordinal);
            Assert.DoesNotContain(unauthorizedRepoToken, stdout.ToString(), StringComparison.Ordinal);
        }

        // 4. HTTP 401 (metadata) & 403 (asset) with token -> helpful Contents: Read-only hint, NEVER echo raw token
        {
            const string secretToken = "github_pat_SUPER_SECRET_NEVER_LOG";

            // 4a. 401 on metadata fetch
            using (var handler401 = new MockHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized)))
            using (var stdout = new StringWriter())
            using (var stderr = new StringWriter())
            {
                var exit = await SelfUpdateCommand.ExecuteAsync(
                    ["update"],
                    stdout,
                    stderr,
                    CancellationToken.None,
                    httpHandler: handler401,
                    currentVersionOverride: "0.3.2",
                    targetExecutablePathOverride: targetWinExe,
                    targetRidOverride: "win-x64",
                    githubTokenOverride: secretToken);

                Assert.Equal(1, exit);
                var errText = stderr.ToString();
                Assert.Contains("Contents: Read-only", errText, StringComparison.Ordinal);
                Assert.DoesNotContain(secretToken, errText, StringComparison.Ordinal);
                Assert.DoesNotContain(secretToken, stdout.ToString(), StringComparison.Ordinal);
            }

            // 4b. 403 on asset download
            var releaseJson = JsonSerializer.Serialize(new
            {
                tag_name = "v0.9.0",
                assets = new[]
                {
                    new { name = "SHA256SUMS.txt", url = checksumsApiUrl, browser_download_url = "https://github.com/kevinap29/haspra/releases/download/v0.9.0/SHA256SUMS.txt" },
                    new { name = "haspra-win-x64.zip", url = zipApiUrl, browser_download_url = "https://github.com/kevinap29/haspra/releases/download/v0.9.0/haspra-win-x64.zip" }
                }
            });

            using (var handler403 = new MockHttpMessageHandler(req =>
            {
                if (req.RequestUri!.AbsoluteUri.EndsWith("/releases/latest", StringComparison.Ordinal))
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(releaseJson, Encoding.UTF8, "application/json")
                    };
                }

                return new HttpResponseMessage(HttpStatusCode.Forbidden);
            }))
            using (var stdout = new StringWriter())
            using (var stderr = new StringWriter())
            {
                var exit = await SelfUpdateCommand.ExecuteAsync(
                    ["update"],
                    stdout,
                    stderr,
                    CancellationToken.None,
                    httpHandler: handler403,
                    currentVersionOverride: "0.3.2",
                    targetExecutablePathOverride: targetWinExe,
                    targetRidOverride: "win-x64",
                    githubTokenOverride: secretToken);

                Assert.Equal(1, exit);
                var errText = stderr.ToString();
                Assert.Contains("Contents: Read-only", errText, StringComparison.Ordinal);
                Assert.DoesNotContain(secretToken, errText, StringComparison.Ordinal);
                Assert.DoesNotContain(secretToken, stdout.ToString(), StringComparison.Ordinal);
            }
        }

        // 5. Reject --token CLI flag (tokens are env-var only to prevent shell history / ps leakage)
        {
            var requestCount = 0;
            using var handler = new MockHttpMessageHandler(_ =>
            {
                requestCount++;
                return new HttpResponseMessage(HttpStatusCode.OK);
            });

            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var exit = await SelfUpdateCommand.ExecuteAsync(
                ["update", "--token", "ghp_cli_arg_forbidden"],
                stdout,
                stderr,
                CancellationToken.None,
                httpHandler: handler,
                currentVersionOverride: "0.3.2",
                targetExecutablePathOverride: targetWinExe,
                targetRidOverride: "win-x64",
                githubTokenOverride: "");

            Assert.Equal(1, exit);
            Assert.Equal(0, requestCount);
            Assert.Contains("Unknown option", stderr.ToString(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task SelfUpdate_ResolveGitHubToken_FollowsEnvPrecedence_AndOverrideRules()
    {
        var origHaspra = Environment.GetEnvironmentVariable("HASPRA_GITHUB_TOKEN");
        var origGithub = Environment.GetEnvironmentVariable("GITHUB_TOKEN");
        var origGh = Environment.GetEnvironmentVariable("GH_TOKEN");

        try
        {
            Environment.SetEnvironmentVariable("HASPRA_GITHUB_TOKEN", null);
            Environment.SetEnvironmentVariable("GITHUB_TOKEN", null);
            Environment.SetEnvironmentVariable("GH_TOKEN", null);

            // None set -> null
            Assert.Null(SelfUpdateCommand.ResolveGitHubToken());

            // GH_TOKEN alone
            Environment.SetEnvironmentVariable("GH_TOKEN", "  gh_tok_3  ");
            Assert.Equal("gh_tok_3", SelfUpdateCommand.ResolveGitHubToken());

            // GITHUB_TOKEN overrides GH_TOKEN
            Environment.SetEnvironmentVariable("GITHUB_TOKEN", "  github_tok_2  ");
            Assert.Equal("github_tok_2", SelfUpdateCommand.ResolveGitHubToken());

            // HASPRA_GITHUB_TOKEN overrides GITHUB_TOKEN & GH_TOKEN
            Environment.SetEnvironmentVariable("HASPRA_GITHUB_TOKEN", "  haspra_tok_1  ");
            Assert.Equal("haspra_tok_1", SelfUpdateCommand.ResolveGitHubToken());

            // Whitespace-only higher-priority var falls through to next var
            Environment.SetEnvironmentVariable("HASPRA_GITHUB_TOKEN", "   ");
            Assert.Equal("github_tok_2", SelfUpdateCommand.ResolveGitHubToken());

            // Explicit empty/whitespace override forces unauthenticated mode (null) even when env vars are set
            Environment.SetEnvironmentVariable("HASPRA_GITHUB_TOKEN", "haspra_tok_1");
            Assert.Null(SelfUpdateCommand.ResolveGitHubToken(""));
            Assert.Null(SelfUpdateCommand.ResolveGitHubToken("   "));

            // Explicit non-empty override wins over env vars and is trimmed
            Assert.Equal("override_tok", SelfUpdateCommand.ResolveGitHubToken("  override_tok  "));

            // Usage text documents env vars and does not advertise any --token CLI flag
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var helpExit = await SelfUpdateCommand.ExecuteAsync(["update", "--help"], stdout, stderr, CancellationToken.None);
            Assert.Equal(0, helpExit);
            var usage = stdout.ToString();
            Assert.Contains("HASPRA_GITHUB_TOKEN", usage, StringComparison.Ordinal);
            Assert.Contains("GITHUB_TOKEN", usage, StringComparison.Ordinal);
            Assert.Contains("GH_TOKEN", usage, StringComparison.Ordinal);
            Assert.Contains("--restart", usage, StringComparison.Ordinal);
            Assert.Contains("--no-restart", usage, StringComparison.Ordinal);
            Assert.DoesNotContain("--token", usage, StringComparison.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable("HASPRA_GITHUB_TOKEN", origHaspra);
            Environment.SetEnvironmentVariable("GITHUB_TOKEN", origGithub);
            Environment.SetEnvironmentVariable("GH_TOKEN", origGh);
        }
    }

    [Fact]
    public async Task SelfUpdate_AutoRestartFlags_FollowsRestartMatrix_AndRejectsConflictingFlags()
    {
        var oldBytes = Encoding.UTF8.GetBytes("OLD_HASPRA_BINARY_v0.3.2");
        var newWinBytes = Encoding.UTF8.GetBytes("NEW_HASPRA_BINARY_v0.9.0");
        var zipBytes = CreateZipArchiveBytes(("haspra.exe", newWinBytes));
        var zipSha = Convert.ToHexStringLower(SHA256.HashData(zipBytes));

        var targetWinExe = Path.Combine(_tempRoot, "restart-matrix", "haspra.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(targetWinExe)!);

        using var handler = BuildReleaseMockHandler(
            "v0.9.0",
            assetName: "haspra-win-x64.zip",
            assetUrl: "https://github.com/kevinap29/haspra/releases/download/v0.9.0/haspra-win-x64.zip",
            assetBytes: zipBytes,
            sumsUrl: "https://github.com/kevinap29/haspra/releases/download/v0.9.0/SHA256SUMS.txt",
            sumsText: $"{zipSha}  haspra-win-x64.zip\n");

        // Case 1: Default 'haspra update' (new version) calls restartServiceOverride once with quietWhenMissing == true
        {
            await File.WriteAllBytesAsync(targetWinExe, oldBytes);
            var restartCalls = new List<bool>();
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();

            var exit = await SelfUpdateCommand.ExecuteAsync(
                ["update"],
                stdout, stderr, CancellationToken.None,
                httpHandler: handler,
                currentVersionOverride: "0.3.2",
                targetExecutablePathOverride: targetWinExe,
                targetRidOverride: "win-x64",
                githubTokenOverride: "",
                restartServiceOverride: (_, _, quietWhenMissing, _) =>
                {
                    restartCalls.Add(quietWhenMissing);
                    return Task.FromResult(true);
                });

            Assert.Equal(0, exit);
            Assert.Equal(string.Empty, stderr.ToString());
            Assert.Equal([true], restartCalls);
            Assert.Equal(newWinBytes, await File.ReadAllBytesAsync(targetWinExe));
        }

        // Case 2: 'haspra update --no-restart' (new version) does NOT call restartServiceOverride
        {
            await File.WriteAllBytesAsync(targetWinExe, oldBytes);
            var restartCalls = new List<bool>();
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();

            var exit = await SelfUpdateCommand.ExecuteAsync(
                ["update", "--no-restart"],
                stdout, stderr, CancellationToken.None,
                httpHandler: handler,
                currentVersionOverride: "0.3.2",
                targetExecutablePathOverride: targetWinExe,
                targetRidOverride: "win-x64",
                githubTokenOverride: "",
                restartServiceOverride: (_, _, quietWhenMissing, _) =>
                {
                    restartCalls.Add(quietWhenMissing);
                    return Task.FromResult(true);
                });

            Assert.Equal(0, exit);
            Assert.Equal(string.Empty, stderr.ToString());
            Assert.Empty(restartCalls);
            Assert.Equal(newWinBytes, await File.ReadAllBytesAsync(targetWinExe));
        }

        // Case 3: 'haspra update --restart' (new version) calls restartServiceOverride once with quietWhenMissing == false
        {
            await File.WriteAllBytesAsync(targetWinExe, oldBytes);
            var restartCalls = new List<bool>();
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();

            var exit = await SelfUpdateCommand.ExecuteAsync(
                ["update", "--restart"],
                stdout, stderr, CancellationToken.None,
                httpHandler: handler,
                currentVersionOverride: "0.3.2",
                targetExecutablePathOverride: targetWinExe,
                targetRidOverride: "win-x64",
                githubTokenOverride: "",
                restartServiceOverride: (_, _, quietWhenMissing, _) =>
                {
                    restartCalls.Add(quietWhenMissing);
                    return Task.FromResult(true);
                });

            Assert.Equal(0, exit);
            Assert.Equal(string.Empty, stderr.ToString());
            Assert.Equal([false], restartCalls);
        }

        // Case 4: 'haspra update' (already up to date) does NOT call restartServiceOverride
        {
            var restartCalls = new List<bool>();
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();

            var exit = await SelfUpdateCommand.ExecuteAsync(
                ["update"],
                stdout, stderr, CancellationToken.None,
                httpHandler: handler,
                currentVersionOverride: "0.9.0",
                targetExecutablePathOverride: targetWinExe,
                targetRidOverride: "win-x64",
                githubTokenOverride: "",
                restartServiceOverride: (_, _, quietWhenMissing, _) =>
                {
                    restartCalls.Add(quietWhenMissing);
                    return Task.FromResult(true);
                });

            Assert.Equal(0, exit);
            Assert.Equal(string.Empty, stderr.ToString());
            Assert.Contains("already up to date", stdout.ToString(), StringComparison.OrdinalIgnoreCase);
            Assert.Empty(restartCalls);
        }

        // Case 5: 'haspra update --restart' (already up to date) calls restartServiceOverride once with quietWhenMissing == false
        {
            var restartCalls = new List<bool>();
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();

            var exit = await SelfUpdateCommand.ExecuteAsync(
                ["update", "--restart"],
                stdout, stderr, CancellationToken.None,
                httpHandler: handler,
                currentVersionOverride: "0.9.0",
                targetExecutablePathOverride: targetWinExe,
                targetRidOverride: "win-x64",
                githubTokenOverride: "",
                restartServiceOverride: (_, _, quietWhenMissing, _) =>
                {
                    restartCalls.Add(quietWhenMissing);
                    return Task.FromResult(true);
                });

            Assert.Equal(0, exit);
            Assert.Equal(string.Empty, stderr.ToString());
            Assert.Equal([false], restartCalls);
        }

        // Case 6: 'haspra update --restart --no-restart' (both orders) fails with exit 1 and zero network/restart calls
        foreach (var conflictingArgs in new[]
        {
            new[] { "update", "--restart", "--no-restart" },
            new[] { "update", "--no-restart", "--restart" }
        })
        {
            var httpCalls = 0;
            var restartCalls = new List<bool>();
            using var countingHandler = new MockHttpMessageHandler(_ =>
            {
                httpCalls++;
                return new HttpResponseMessage(HttpStatusCode.OK);
            });
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();

            var exit = await SelfUpdateCommand.ExecuteAsync(
                conflictingArgs,
                stdout, stderr, CancellationToken.None,
                httpHandler: countingHandler,
                currentVersionOverride: "0.3.2",
                targetExecutablePathOverride: targetWinExe,
                targetRidOverride: "win-x64",
                githubTokenOverride: "",
                restartServiceOverride: (_, _, quietWhenMissing, _) =>
                {
                    restartCalls.Add(quietWhenMissing);
                    return Task.FromResult(true);
                });

            Assert.Equal(1, exit);
            Assert.Equal(0, httpCalls);
            Assert.Empty(restartCalls);
            Assert.Contains("Options '--restart' and '--no-restart' cannot be combined.", stderr.ToString(), StringComparison.Ordinal);
        }

        // Case 7: 'haspra update --check --restart' never calls restartServiceOverride
        {
            var restartCalls = new List<bool>();
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();

            var exit = await SelfUpdateCommand.ExecuteAsync(
                ["update", "--check", "--restart"],
                stdout, stderr, CancellationToken.None,
                httpHandler: handler,
                currentVersionOverride: "0.3.2",
                targetExecutablePathOverride: targetWinExe,
                targetRidOverride: "win-x64",
                githubTokenOverride: "",
                restartServiceOverride: (_, _, quietWhenMissing, _) =>
                {
                    restartCalls.Add(quietWhenMissing);
                    return Task.FromResult(true);
                });

            Assert.Equal(0, exit);
            Assert.Equal(string.Empty, stderr.ToString());
            Assert.Empty(restartCalls);
        }
    }

    [Fact]
    public async Task SelfUpdate_WindowsLockedOldBackup_FallsBackToUniqueOldFile_AndCleanupRemovesAll()
    {
        var v1Bytes = Encoding.UTF8.GetBytes("HASPRA_WIN_V1");
        var v2Bytes = Encoding.UTF8.GetBytes("HASPRA_WIN_V2");
        var v3Bytes = Encoding.UTF8.GetBytes("HASPRA_WIN_V3");

        var v2Zip = CreateZipArchiveBytes(("haspra.exe", v2Bytes));
        var v2Sha = Convert.ToHexStringLower(SHA256.HashData(v2Zip));
        var v3Zip = CreateZipArchiveBytes(("haspra.exe", v3Bytes));
        var v3Sha = Convert.ToHexStringLower(SHA256.HashData(v3Zip));

        var binDir = Path.Combine(_tempRoot, "win-locked-old");
        Directory.CreateDirectory(binDir);
        var targetWinExe = Path.Combine(binDir, "haspra.exe");
        await File.WriteAllBytesAsync(targetWinExe, v1Bytes);

        // Update 1 (v0.3.2 -> v0.9.0): moves v1 to haspra.exe.old and installs v2
        using (var handlerV2 = BuildReleaseMockHandler(
            "v0.9.0",
            assetName: "haspra-win-x64.zip",
            assetUrl: "https://github.com/kevinap29/haspra/releases/download/v0.9.0/haspra-win-x64.zip",
            assetBytes: v2Zip,
            sumsUrl: "https://github.com/kevinap29/haspra/releases/download/v0.9.0/SHA256SUMS.txt",
            sumsText: $"{v2Sha}  haspra-win-x64.zip\n"))
        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            var exit1 = await SelfUpdateCommand.ExecuteAsync(
                ["update", "--no-restart"],
                stdout, stderr, CancellationToken.None,
                httpHandler: handlerV2,
                currentVersionOverride: "0.3.2",
                targetExecutablePathOverride: targetWinExe,
                targetRidOverride: "win-x64",
                githubTokenOverride: "");

            Assert.Equal(0, exit1);
            Assert.Equal(string.Empty, stderr.ToString());
            Assert.Equal(v2Bytes, await File.ReadAllBytesAsync(targetWinExe));
            Assert.True(File.Exists(targetWinExe + ".old"));
        }

        string fallbackBackupPath;
        using (var handlerV3 = BuildReleaseMockHandler(
            "v0.9.1",
            assetName: "haspra-win-x64.zip",
            assetUrl: "https://github.com/kevinap29/haspra/releases/download/v0.9.1/haspra-win-x64.zip",
            assetBytes: v3Zip,
            sumsUrl: "https://github.com/kevinap29/haspra/releases/download/v0.9.1/SHA256SUMS.txt",
            sumsText: $"{v3Sha}  haspra-win-x64.zip\n"))
        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            if (OperatingSystem.IsWindows())
            {
                // Lock haspra.exe.old exclusively (simulating still-running old daemon process on Windows)
                using var lockStream = new FileStream(targetWinExe + ".old", FileMode.Open, FileAccess.ReadWrite, FileShare.None);

                var exit2 = await SelfUpdateCommand.ExecuteAsync(
                    ["update", "--no-restart"],
                    stdout, stderr, CancellationToken.None,
                    httpHandler: handlerV3,
                    currentVersionOverride: "0.9.0",
                    targetExecutablePathOverride: targetWinExe,
                    targetRidOverride: "win-x64",
                    githubTokenOverride: "");

                Assert.Equal(0, exit2);
                Assert.Equal(string.Empty, stderr.ToString());
                Assert.Equal(v3Bytes, await File.ReadAllBytesAsync(targetWinExe));

                var fallbackBackups = Directory.GetFiles(binDir, "haspra.exe.*.old");
                fallbackBackupPath = Assert.Single(fallbackBackups);
                Assert.Equal(v2Bytes, await File.ReadAllBytesAsync(fallbackBackupPath));
            }
            else
            {
                // On POSIX (Linux/macOS), FileShare.None advisory flock does not block unlink(); verify the second update
                // succeeds cleanly and seed a simulated fallback sibling backup to verify CleanupStaleBackupBinary.
                var exit2 = await SelfUpdateCommand.ExecuteAsync(
                    ["update", "--no-restart"],
                    stdout, stderr, CancellationToken.None,
                    httpHandler: handlerV3,
                    currentVersionOverride: "0.9.0",
                    targetExecutablePathOverride: targetWinExe,
                    targetRidOverride: "win-x64",
                    githubTokenOverride: "");

                Assert.Equal(0, exit2);
                Assert.Equal(string.Empty, stderr.ToString());
                Assert.Equal(v3Bytes, await File.ReadAllBytesAsync(targetWinExe));
                Assert.True(File.Exists(targetWinExe + ".old"));

                fallbackBackupPath = $"{targetWinExe}.{Guid.NewGuid():N}.old";
                await File.WriteAllBytesAsync(fallbackBackupPath, v2Bytes);
                Assert.True(File.Exists(fallbackBackupPath));
            }
        }

        // After lock is released, CleanupStaleBackupBinary removes both haspra.exe.old and haspra.exe.<guid>.old
        SelfUpdateCommand.CleanupStaleBackupBinary(targetWinExe);
        Assert.False(File.Exists(targetWinExe + ".old"));
        Assert.False(File.Exists(fallbackBackupPath));
        Assert.Empty(Directory.GetFiles(binDir, "haspra.exe.*.old"));
        Assert.Equal(v3Bytes, await File.ReadAllBytesAsync(targetWinExe));
    }

    private static bool HasUtf8Bom(byte[] bytes) =>
        bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;

    private static byte[] CreateZipArchiveBytes(params (string Name, byte[] Data)[] entries)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, data) in entries)
            {
                var entry = archive.CreateEntry(name, CompressionLevel.Fastest);
                using var stream = entry.Open();
                stream.Write(data, 0, data.Length);
            }
        }
        return ms.ToArray();
    }

    private static byte[] CreateTarGzArchiveBytes(params (string Name, byte[] Data)[] entries)
    {
        using var ms = new MemoryStream();
        using (var gzip = new GZipStream(ms, CompressionLevel.Fastest, leaveOpen: true))
        using (var writer = new TarWriter(gzip, TarEntryFormat.Pax, leaveOpen: false))
        {
            foreach (var (name, data) in entries)
            {
                var tarEntry = new PaxTarEntry(TarEntryType.RegularFile, name)
                {
                    DataStream = new MemoryStream(data, writable: false)
                };
                writer.WriteEntry(tarEntry);
            }
        }
        return ms.ToArray();
    }

    private static MockHttpMessageHandler BuildReleaseMockHandler(
        string tagName,
        string assetName,
        string assetUrl,
        byte[] assetBytes,
        string? sumsUrl,
        string? sumsText)
    {
        var assets = new List<object>
        {
            new { name = assetName, browser_download_url = assetUrl }
        };
        if (sumsUrl is not null)
        {
            assets.Add(new { name = "SHA256SUMS.txt", browser_download_url = sumsUrl });
        }

        var releaseJson = JsonSerializer.Serialize(new
        {
            tag_name = tagName,
            html_url = $"https://github.com/kevinap29/haspra/releases/tag/{tagName}",
            assets
        });

        return new MockHttpMessageHandler(req =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url.EndsWith("/releases/latest", StringComparison.Ordinal) ||
                url.Contains("/releases/tags/", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(releaseJson, Encoding.UTF8, "application/json")
                };
            }

            if (string.Equals(url, assetUrl, StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(assetBytes)
                };
            }

            if (sumsUrl is not null && string.Equals(url, sumsUrl, StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(sumsText ?? string.Empty, Encoding.UTF8, "text/plain")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
    }

    private sealed class MockHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, recursive: true); } catch { }
    }
}
