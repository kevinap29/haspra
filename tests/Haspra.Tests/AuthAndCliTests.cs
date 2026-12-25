using System.Text;
using System.Text.Json;
using Haspra.Core;
using Haspra.Core.Common;
using System.Net;
using Haspra.Host.Authentication;
using Haspra.Host.Cli;
using Microsoft.AspNetCore.Http;
using Haspra.Security;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Haspra.Tests;

public sealed class AuthAndCliTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _dataDir;
    private readonly string _workspaceDir;
    private readonly HaspraPathProvider _paths;
    private readonly ISecretProtector _protector;

    public AuthAndCliTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "haspra-auth-cli-" + Guid.NewGuid().ToString("N")[..10]);
        _dataDir = Path.Combine(_tempRoot, "data");
        _workspaceDir = Path.Combine(_tempRoot, "workspace");
        Directory.CreateDirectory(_dataDir);
        Directory.CreateDirectory(_workspaceDir);
        _paths = new HaspraPathProvider(_dataDir);
        _protector = OperatingSystem.IsWindows()
            ? new WindowsDpapiSecretProtector()
            : new UnixFileModeSecretProtector();
    }

    private BearerTokenAuthService CreateAuthService() =>
        new(_paths, _protector, Options.Create(new HaspraOptions()), NullLogger<BearerTokenAuthService>.Instance);

    [Fact]
    public async Task BearerTokenAuthService_PreviousTokenGracePeriod_AcceptsBeforeExpiry_RejectsAfterExpiry()
    {
        var svc = CreateAuthService();
        var boot = await svc.EnsureInitializedAsync();
        Assert.True(boot.WasCreated);
        var oldPat = boot.PlaintextStaticPat!;

        var newPat = BearerTokenAuthService.GenerateToken("haspra_live_", 32);
        await svc.RotateStaticTokenForTestingAsync(newPat, keepPreviousWithGrace: true, gracePeriod: TimeSpan.FromMinutes(10));

        // Both new and previous PAT are accepted during grace window
        Assert.True((await svc.ValidateBearerTokenAsync(newPat)).IsAuthenticated);
        Assert.True((await svc.ValidateBearerTokenAsync(oldPat)).IsAuthenticated);

        // Expire grace period -> previous PAT must be rejected
        var thirdPat = BearerTokenAuthService.GenerateToken("haspra_live_", 32);
        await svc.RotateStaticTokenForTestingAsync(thirdPat, keepPreviousWithGrace: true, gracePeriod: TimeSpan.FromSeconds(-5));
        Assert.True((await svc.ValidateBearerTokenAsync(thirdPat)).IsAuthenticated);
        Assert.False((await svc.ValidateBearerTokenAsync(newPat)).IsAuthenticated);
    }

    [Fact]
    public async Task BearerTokenAuthService_HotReloadsExternalSecretsDatModification()
    {
        var daemonSvc = CreateAuthService();
        await daemonSvc.EnsureInitializedAsync();

        // Simulate external CLI process rotating secrets.dat on disk
        var cliSvc = CreateAuthService();
        await cliSvc.EnsureInitializedAsync();
        var rotatedPat = BearerTokenAuthService.GenerateToken("haspra_live_", 32);
        await cliSvc.RotateStaticTokenForTestingAsync(rotatedPat, keepPreviousWithGrace: false);

        // Daemon service must auto hot-reload and accept rotatedPat without restart
        var res = await daemonSvc.ValidateBearerTokenAsync(rotatedPat);
        Assert.True(res.IsAuthenticated);
        Assert.Equal(HaspraTokenKind.StaticPat, res.TokenKind);
    }

    [Fact]
    public async Task BearerTokenAuthService_CorruptSecretsDat_FailsFast_WithoutOverwritingFile()
    {
        var corruptBytes = Encoding.UTF8.GetBytes("<<<CORRUPT_SECRETS_PAYLOAD>>>");
        await File.WriteAllBytesAsync(_paths.SecretsFilePath, corruptBytes);

        var svc = CreateAuthService();
        await Assert.ThrowsAsync<SecretsCorruptException>(() => svc.EnsureInitializedAsync());

        // File must NEVER be silently overwritten
        var afterBytes = await File.ReadAllBytesAsync(_paths.SecretsFilePath);
        Assert.Equal(corruptBytes, afterBytes);
    }

    [Fact]
    public async Task BearerTokenAuthService_ConcurrentValidationAndReload_IsThreadSafe()
    {
        var svc = CreateAuthService();
        var boot = await svc.EnsureInitializedAsync();
        var pat = boot.PlaintextStaticPat!;
        var oauthAt = BearerTokenAuthService.GenerateToken("haspra_at_", 32);
        var oauthRt = BearerTokenAuthService.GenerateToken("haspra_rt_", 32);
        await svc.AddOAuthSessionForTestingOrFlowAsync(oauthAt, oauthRt, "gemini.google.com");

        var tasks = Enumerable.Range(0, 32).Select(async i =>
        {
            if (i % 8 == 0)
            {
                await svc.AddOAuthSessionForTestingOrFlowAsync(
                    BearerTokenAuthService.GenerateToken("haspra_at_", 32),
                    BearerTokenAuthService.GenerateToken("haspra_rt_", 32),
                    "gemini.google.com");
            }
            else if (i % 2 == 0)
            {
                var r = await svc.ValidateBearerTokenAsync(pat);
                Assert.True(r.IsAuthenticated);
            }
            else
            {
                var r = await svc.ValidateBearerTokenAsync(oauthAt);
                Assert.True(r.IsAuthenticated);
            }
        });

        await Task.WhenAll(tasks);
    }

    [Fact]
    public async Task CliInit_CreatesFlatConfigJson_AndBootstrapsSecrets()
    {
        var svc = CreateAuthService();
        var guard = new WorkspacePathGuard(_paths);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exit = await CliCommandHandler.TryHandleAsync(
            ["init"], _paths, svc, guard, Options.Create(new HaspraOptions()), CancellationToken.None, stdout, stderr);

        Assert.Equal(0, exit);
        Assert.True(File.Exists(_paths.ConfigFilePath));
        Assert.True(File.Exists(_paths.SecretsFilePath));

        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(_paths.ConfigFilePath));
        // Flat format: top-level mcpPort / adminPort / publicMcpUrl (NO "haspra" wrapper)
        Assert.False(doc.RootElement.TryGetProperty("haspra", out _));
        Assert.True(doc.RootElement.TryGetProperty("mcpPort", out _));
        Assert.True(doc.RootElement.TryGetProperty("adminPort", out _));
        Assert.Contains("haspra_live_", stdout.ToString());
    }

    [Fact]
    public async Task CliCheckConfig_ValidatesOptionsAndWorkspacePaths()
    {
        var svc = CreateAuthService();
        var guard = new WorkspacePathGuard(_paths);

        // 1. Valid config with existing workspace dir -> exit 0
        var validOpts = new HaspraOptions
        {
            Workspaces = [new WorkspaceSeedOptions { Alias = "demo", RootPath = _workspaceDir }]
        };
        using var out1 = new StringWriter();
        using var err1 = new StringWriter();
        var exitValid = await CliCommandHandler.TryHandleAsync(
            ["check-config"], _paths, svc, guard, Options.Create(validOpts), CancellationToken.None, out1, err1);
        Assert.Equal(0, exitValid);

        // 2. Duplicate alias & non-existent path -> exit 1
        var invalidOpts = new HaspraOptions
        {
            Workspaces =
            [
                new WorkspaceSeedOptions { Alias = "dup", RootPath = _workspaceDir },
                new WorkspaceSeedOptions { Alias = "dup", RootPath = Path.Combine(_tempRoot, "does-not-exist") }
            ]
        };
        using var out2 = new StringWriter();
        using var err2 = new StringWriter();
        var exitInvalid = await CliCommandHandler.TryHandleAsync(
            ["check-config"], _paths, svc, guard, Options.Create(invalidOpts), CancellationToken.None, out2, err2);
        Assert.Equal(1, exitInvalid);
        Assert.Contains("Duplicate workspace alias", err2.ToString());
        Assert.Contains("does not exist", err2.ToString());
    }

    [Fact]
    public void HaspraOptionsValidator_ValidatesAllNestedSections()
    {
        var validator = new HaspraOptionsValidator();
        var bad = new HaspraOptions
        {
            AllowedAdminHosts = [],
            OAuth = new OAuthOptions { AuthorizeTimeoutSeconds = 3, MaxPendingOAuthApprovals = 0 },
            RunChecks = new RunChecksOptions
            {
                DefaultTimeoutSeconds = 120,
                MaxTimeoutSeconds = 60,
                MaxConcurrentProcesses = 0,
                MaxCapturedOutputBytes = 100,
                SseTailLines = 0
            },
            LoopBreaker = new LoopBreakerOptions { MaxMutationsPerMinute = 0, MaxConsecutiveFailures = 0 }
        };

        var res = validator.Validate(null, bad);
        Assert.True(res.Failed);
        var joined = string.Join("\n", res.Failures ?? []);
        Assert.Contains("AllowedAdminHosts", joined);
        Assert.Contains("AuthorizeTimeoutSeconds", joined);
        Assert.Contains("MaxPendingOAuthApprovals", joined);
        Assert.Contains("MaxTimeoutSeconds", joined);
        Assert.Contains("MaxConcurrentProcesses", joined);
        Assert.Contains("MaxCapturedOutputBytes", joined);
        Assert.Contains("SseTailLines", joined);
        Assert.Contains("MaxMutationsPerMinute", joined);
        Assert.Contains("MaxConsecutiveFailures", joined);
    }


    [Fact]
    public void ResolveRealClientIp_HonorsCfConnectingIpAfterXffFromLoopback_BlocksSpoofFromNonLoopback()
    {
        // Case 1: Direct peer was loopback, then UseForwardedHeaders rewrote RemoteIpAddress to proxy XFF IP
        var ctxTrusted = new DefaultHttpContext();
        ctxTrusted.Connection.RemoteIpAddress = IPAddress.Parse("198.51.100.55");
        ctxTrusted.Items[HaspraMcpBearerAuthenticationHandler.DirectPeerIsLoopbackItemKey] = true;
        ctxTrusted.Request.Headers["CF-Connecting-IP"] = "203.0.113.42";
        Assert.Equal("203.0.113.42", HaspraMcpBearerAuthenticationHandler.ResolveRealClientIp(ctxTrusted));

        // Case 2: Direct peer was NOT loopback -> must NOT trust spoofed CF-Connecting-IP
        var ctxUntrusted = new DefaultHttpContext();
        ctxUntrusted.Connection.RemoteIpAddress = IPAddress.Parse("198.51.100.99");
        ctxUntrusted.Items[HaspraMcpBearerAuthenticationHandler.DirectPeerIsLoopbackItemKey] = false;
        ctxUntrusted.Request.Headers["CF-Connecting-IP"] = "203.0.113.42";
        Assert.Equal("198.51.100.99", HaspraMcpBearerAuthenticationHandler.ResolveRealClientIp(ctxUntrusted));

        // Case 3: Malformed CF-Connecting-IP header is ignored and falls back to RemoteIpAddress
        var ctxMalformed = new DefaultHttpContext();
        ctxMalformed.Connection.RemoteIpAddress = IPAddress.Parse("198.51.100.55");
        ctxMalformed.Items[HaspraMcpBearerAuthenticationHandler.DirectPeerIsLoopbackItemKey] = true;
        ctxMalformed.Request.Headers["CF-Connecting-IP"] = "not-an-ip-injection";
        Assert.Equal("198.51.100.55", HaspraMcpBearerAuthenticationHandler.ResolveRealClientIp(ctxMalformed));

        // Case 4: TrustCloudflareHeaders = false ignores valid CF-Connecting-IP even from loopback peer
        var ctxDisabled = new DefaultHttpContext();
        ctxDisabled.Connection.RemoteIpAddress = IPAddress.Parse("198.51.100.55");
        ctxDisabled.Items[HaspraMcpBearerAuthenticationHandler.DirectPeerIsLoopbackItemKey] = true;
        ctxDisabled.Request.Headers["CF-Connecting-IP"] = "1.2.3.4";
        Assert.Equal("198.51.100.55", HaspraMcpBearerAuthenticationHandler.ResolveRealClientIp(ctxDisabled, trustCloudflareHeaders: false));
    }

    [Fact]
    public async Task BearerTokenAuthService_InvalidTokenFlood_ThrottlesDiskDpapiReloadWithCooldown()
    {
        var svc = CreateAuthService();
        await svc.EnsureInitializedAsync();
        var loadsAfterInit = svc.DiskReloadCount;

        // 10 consecutive invalid tokens within < 1s without modifying secrets.dat
        for (var i = 0; i < 10; i++)
        {
            var res = await svc.ValidateBearerTokenAsync($"haspra_live_invalid_flood_{i:D2}");
            Assert.False(res.IsAuthenticated);
        }

        // At most 1 miss force-reload is allowed within the 2s cooldown window (never 10x DPAPI decrypts)
        var extraLoads = svc.DiskReloadCount - loadsAfterInit;
        Assert.True(extraLoads <= 1, $"Expected <= 1 disk reload during cooldown, got {extraLoads}.");
    }


    [Fact]
    public async Task CliCheckConfig_FullOptionsPipeline_InvalidConfigAndMissingSdlcBundlePath_ReturnsExit1WithoutThrowing()
    {
        var missingSdlcDir = Path.Combine(_tempRoot, "missing-sdlc-bundle");
        var missingWorkspaceDir = Path.Combine(_tempRoot, "missing-ws");

        var configJson = JsonSerializer.Serialize(new
        {
            mcpPort = 5100,
            adminPort = 5100, // Invalid: same as McpPort
            sdlcBundlePath = missingSdlcDir,
            workspaces = new[]
            {
                new { alias = "badws", rootPath = missingWorkspaceDir }
            }
        });
        await File.WriteAllTextAsync(_paths.ConfigFilePath, configJson);

        var configuration = new ConfigurationBuilder()
            .AddJsonFile(_paths.ConfigFilePath, optional: false, reloadOnChange: false)
            .Build();

        // Register full DI options pipeline with IValidateOptions<HaspraOptions> + ValidateOnStart()
        var services = new ServiceCollection();
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Warning));
        services.AddOptions<HaspraOptions>()
            .Bind(configuration)
            .Bind(configuration.GetSection(HaspraOptions.SectionName))
            .ValidateOnStart();
        services.AddHaspraSecurity(overrideDataDir: _dataDir);
        services.AddHaspraCore();
        using var sp = services.BuildServiceProvider();

        // Bind configuredOptions as Program.cs does and wrap via Options.Create(...)
        var configuredOptions = new HaspraOptions();
        configuration.Bind(configuredOptions);
        configuration.GetSection(HaspraOptions.SectionName).Bind(configuredOptions);

        var svc = sp.GetRequiredService<IBearerTokenAuthService>();
        var guard = sp.GetRequiredService<IWorkspacePathGuard>();
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exit = await CliCommandHandler.TryHandleAsync(
            ["check-config"],
            _paths,
            svc,
            guard,
            Options.Create(configuredOptions),
            CancellationToken.None,
            stdout,
            stderr);

        Assert.Equal(1, exit);
        var errText = stderr.ToString();
        Assert.Contains("McpPort and AdminPort must be distinct", errText);
        Assert.Contains("does not exist on disk", errText);
        Assert.Contains("SdlcBundlePath directory does not exist", errText);
    }

    [Fact]
    public async Task CliCheckConfig_ValidatesSdlcBundleScripts_ErrorsMissingGuardrails_WarnsMissingVerifyGate_PassesCompleteLayout3()
    {
        var svc = CreateAuthService();
        var guard = new WorkspacePathGuard(_paths);
        var bundleDir = Path.Combine(_tempRoot, "sdlc-tri-layout");
        Directory.CreateDirectory(bundleDir);

        var opts = new HaspraOptions
        {
            SdlcBundlePath = bundleDir,
            Workspaces = [new WorkspaceSeedOptions { Alias = "demo", RootPath = _workspaceDir }]
        };

        // (a) Existing dir missing hooks/sdlc-guardrails.mjs -> exit 1
        using (var out1 = new StringWriter())
        using (var err1 = new StringWriter())
        {
            var exit1 = await CliCommandHandler.TryHandleAsync(
                ["check-config"], _paths, svc, guard, Options.Create(opts), CancellationToken.None, out1, err1);
            Assert.Equal(1, exit1);
            var errText = err1.ToString();
            Assert.Contains("hooks/sdlc-guardrails.mjs", errText, StringComparison.Ordinal);
            Assert.Contains("config/plugins/antigravity-sdlc", errText, StringComparison.Ordinal);
        }

        // (b) Dir with hooks/sdlc-guardrails.mjs ONLY (no scripts/verify-gate.mjs) -> exit 0 + WARNING
        var layout3Hooks = Path.Combine(bundleDir, "config", "plugins", "antigravity-sdlc", "hooks");
        Directory.CreateDirectory(layout3Hooks);
        await File.WriteAllTextAsync(
            Path.Combine(layout3Hooks, "sdlc-guardrails.mjs"),
            "console.log(JSON.stringify({ decision: 'allow' }));",
            new UTF8Encoding(false));

        using (var out2 = new StringWriter())
        using (var err2 = new StringWriter())
        {
            var exit2 = await CliCommandHandler.TryHandleAsync(
                ["check-config"], _paths, svc, guard, Options.Create(opts), CancellationToken.None, out2, err2);
            Assert.Equal(0, exit2);
            Assert.Equal(string.Empty, err2.ToString());
            var outText = out2.ToString();
            Assert.Contains("WARNING:", outText, StringComparison.Ordinal);
            Assert.Contains("verify-gate.mjs", outText, StringComparison.Ordinal);
            Assert.Contains("Configuration is valid.", outText, StringComparison.Ordinal);
        }

        // (c) Layout 3 complete (sdlc-guardrails.mjs + verify-gate.mjs) -> exit 0 + zero warnings
        var layout3Scripts = Path.Combine(bundleDir, "config", "plugins", "antigravity-sdlc", "scripts");
        Directory.CreateDirectory(layout3Scripts);
        await File.WriteAllTextAsync(
            Path.Combine(layout3Scripts, "verify-gate.mjs"),
            "console.log('PASS');",
            new UTF8Encoding(false));

        using (var out3 = new StringWriter())
        using (var err3 = new StringWriter())
        {
            var exit3 = await CliCommandHandler.TryHandleAsync(
                ["check-config"], _paths, svc, guard, Options.Create(opts), CancellationToken.None, out3, err3);
            Assert.Equal(0, exit3);
            Assert.Equal(string.Empty, err3.ToString());
            var outText = out3.ToString();
            Assert.DoesNotContain("WARNING:", outText, StringComparison.Ordinal);
            Assert.Contains("Configuration is valid.", outText, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task UnixFileModeSecretProtector_WritesAtomically_AndEnforces0600OnUnix()
    {
        var protector = new UnixFileModeSecretProtector();
        var secretDir = Path.Combine(_tempRoot, "unix-secrets");
        var secretPath = Path.Combine(secretDir, "secrets.dat");
        var payload1 = Encoding.UTF8.GetBytes("{\"version\":1,\"hash\":\"abc\"}");
        var payload2 = Encoding.UTF8.GetBytes("{\"version\":2,\"hash\":\"def\"}");

        await protector.WriteProtectedFileAsync(secretPath, payload1);
        Assert.Equal(payload1, await protector.ReadProtectedFileAsync(secretPath));

        // Overwrite existing file cleanly without leaving .tmp artifacts
        await protector.WriteProtectedFileAsync(secretPath, payload2);
        Assert.Equal(payload2, await protector.ReadProtectedFileAsync(secretPath));
        Assert.Empty(Directory.GetFiles(secretDir, "*.tmp"));

        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
                File.GetUnixFileMode(secretDir));
            Assert.Equal(
                UnixFileMode.UserRead | UnixFileMode.UserWrite,
                File.GetUnixFileMode(secretPath));
        }
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, recursive: true); } catch { }
    }
}
