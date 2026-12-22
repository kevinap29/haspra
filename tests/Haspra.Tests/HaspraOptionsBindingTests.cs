using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Haspra.Core;
using Haspra.Core.Common;
using Haspra.Core.Data;
using Haspra.Core.Data.Entities;
using Haspra.Host.Cli;
using Haspra.Host.Configuration;
using Haspra.Security;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace Haspra.Tests;

public sealed class HaspraOptionsBindingTests
{
    private static IConfiguration BuildJsonConfig(string json)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        return new ConfigurationBuilder()
            .AddJsonStream(new MemoryStream(bytes))
            .Build();
    }

    [Fact]
    public void Bind_CustomLists_ReplaceDefaultsWithoutAppending()
    {
        var config = BuildJsonConfig("""
        {
          "allowedHosts": ["custom.example.test"],
          "allowedOrigins": ["https://client.example.test"],
          "allowedAdminHosts": ["127.0.0.1:5101"],
          "oAuth": {
            "accessTokenTtlHours": 12,
            "allowedRedirectUriPatterns": ["https://claude.ai/*"]
          },
          "workspaces": [
            {
              "alias": "app",
              "rootPath": "/tmp/app",
              "protectedBranches": ["release"]
            }
          ]
        }
        """);

        var opts = HaspraOptionsBinder.Bind(config);

        Assert.Equal(["custom.example.test"], opts.AllowedHosts);
        Assert.DoesNotContain("localhost", opts.AllowedHosts, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("127.0.0.1", opts.AllowedHosts, StringComparer.OrdinalIgnoreCase);

        Assert.Equal(["https://client.example.test"], opts.AllowedOrigins);

        Assert.Equal(["127.0.0.1:5101"], opts.AllowedAdminHosts);
        Assert.DoesNotContain("localhost:5101", opts.AllowedAdminHosts, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("[::1]:5101", opts.AllowedAdminHosts, StringComparer.OrdinalIgnoreCase);

        Assert.Equal(12, opts.OAuth.AccessTokenTtlHours);
        Assert.Equal(30, opts.OAuth.RefreshTokenTtlDays);
        Assert.Equal(["https://claude.ai/*"], opts.OAuth.AllowedRedirectUriPatterns);
        Assert.DoesNotContain("https://*.google.com/*", opts.OAuth.AllowedRedirectUriPatterns, StringComparer.OrdinalIgnoreCase);

        var ws = Assert.Single(opts.Workspaces);
        Assert.Equal("app", ws.Alias);
        Assert.Equal(["release"], ws.ProtectedBranches);
        Assert.DoesNotContain("main", ws.ProtectedBranches, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("master", ws.ProtectedBranches, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("production", ws.ProtectedBranches, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void Bind_OmittedAndNullLists_RetainDefaults()
    {
        var defaults = new HaspraOptions();

        var emptyOpts = HaspraOptionsBinder.Bind(BuildJsonConfig("{}"));
        Assert.Equal(defaults.AllowedHosts, emptyOpts.AllowedHosts);
        Assert.Equal(defaults.AllowedOrigins, emptyOpts.AllowedOrigins);
        Assert.Equal(defaults.AllowedAdminHosts, emptyOpts.AllowedAdminHosts);
        Assert.Equal(defaults.OAuth.AllowedRedirectUriPatterns, emptyOpts.OAuth.AllowedRedirectUriPatterns);
        Assert.Empty(emptyOpts.Workspaces);

        var nullOpts = HaspraOptionsBinder.Bind(BuildJsonConfig("""
        {
          "allowedHosts": null,
          "allowedOrigins": null,
          "allowedAdminHosts": null,
          "oAuth": {
            "allowedRedirectUriPatterns": null
          },
          "workspaces": [
            {
              "alias": "ws-omitted",
              "rootPath": "/tmp/a"
            },
            {
              "alias": "ws-null",
              "rootPath": "/tmp/b",
              "protectedBranches": null
            }
          ]
        }
        """));

        Assert.Equal(defaults.AllowedHosts, nullOpts.AllowedHosts);
        Assert.Equal(defaults.AllowedOrigins, nullOpts.AllowedOrigins);
        Assert.Equal(defaults.AllowedAdminHosts, nullOpts.AllowedAdminHosts);
        Assert.Equal(defaults.OAuth.AllowedRedirectUriPatterns, nullOpts.OAuth.AllowedRedirectUriPatterns);
        Assert.Equal(2, nullOpts.Workspaces.Count);
        Assert.Equal(["main", "master", "production"], nullOpts.Workspaces[0].ProtectedBranches);
        Assert.Equal(["main", "master", "production"], nullOpts.Workspaces[1].ProtectedBranches);

        var nullWorkspacesOpts = HaspraOptionsBinder.Bind(BuildJsonConfig("""{ "workspaces": null }"""));
        Assert.Empty(nullWorkspacesOpts.Workspaces);
    }

    [Fact]
    public void Bind_ExplicitEmptyJsonArrays_ReplaceDefaultsWithEmpty_AndValidatorFailsClosed()
    {
        var opts = HaspraOptionsBinder.Bind(BuildJsonConfig("""
        {
          "allowedHosts": [],
          "allowedOrigins": [],
          "allowedAdminHosts": [],
          "oAuth": {
            "allowedRedirectUriPatterns": []
          },
          "workspaces": []
        }
        """));

        Assert.Empty(opts.AllowedHosts);
        Assert.Empty(opts.AllowedOrigins);
        Assert.Empty(opts.AllowedAdminHosts);
        Assert.Empty(opts.OAuth.AllowedRedirectUriPatterns);
        Assert.Empty(opts.Workspaces);

        var validation = new HaspraOptionsValidator().Validate(null, opts);
        Assert.True(validation.Failed);
        Assert.Contains(validation.Failures!, f => f.Contains("AllowedAdminHosts", StringComparison.Ordinal));

        var emptyBranchesOpts = HaspraOptionsBinder.Bind(BuildJsonConfig("""
        {
          "workspaces": [
            {
              "alias": "ws-no-branches",
              "rootPath": "/tmp/ws",
              "protectedBranches": []
            }
          ]
        }
        """));

        var ws = Assert.Single(emptyBranchesOpts.Workspaces);
        Assert.Empty(ws.ProtectedBranches);
    }

    [Fact]
    public void Bind_NestedHaspraSection_OverridesFlatRootWithoutAppending_AndKeepsOmittedRootLists()
    {
        var config = BuildJsonConfig("""
        {
          "allowedHosts": ["root.example"],
          "allowedOrigins": ["https://root-origin.example"],
          "allowedAdminHosts": ["localhost:5101"],
          "oAuth": {
            "allowedRedirectUriPatterns": ["https://root-oauth.example/*"]
          },
          "workspaces": [
            {
              "alias": "ws-root",
              "rootPath": "/tmp/root",
              "protectedBranches": ["root-branch"]
            }
          ],
          "Haspra": {
            "allowedHosts": ["nested.example"],
            "allowedAdminHosts": ["[::1]:5101"],
            "workspaces": [
              {
                "alias": "ws-nested",
                "rootPath": "/tmp/nested"
              }
            ]
          }
        }
        """);

        var opts = HaspraOptionsBinder.Bind(config);

        Assert.Equal(["nested.example"], opts.AllowedHosts);
        Assert.Equal(["https://root-origin.example"], opts.AllowedOrigins);
        Assert.Equal(["[::1]:5101"], opts.AllowedAdminHosts);
        Assert.Equal(["https://root-oauth.example/*"], opts.OAuth.AllowedRedirectUriPatterns);

        var ws = Assert.Single(opts.Workspaces);
        Assert.Equal("ws-nested", ws.Alias);
        Assert.Equal("/tmp/nested", ws.RootPath);
        Assert.Equal(["main", "master", "production"], ws.ProtectedBranches);

        // Explicit empty nested workspaces replaces non-empty flat root workspaces
        var clearNestedWs = HaspraOptionsBinder.Bind(BuildJsonConfig("""
        {
          "workspaces": [
            { "alias": "ws-root", "rootPath": "/tmp/root" }
          ],
          "Haspra": {
            "workspaces": []
          }
        }
        """));
        Assert.Empty(clearNestedWs.Workspaces);
    }

    [Fact]
    public void Bind_ScalarEnvVarWithNoChildren_PreservesDefaults_AndIndexedEnvVarsReplaceInNumericOrder()
    {
        var defaults = new HaspraOptions();

        // Scalar env var (e.g. AllowedHosts=* / ASPNETCORE_ALLOWEDHOSTS=*) has Value="*" and 0 children -> must NOT wipe to []
        var scalarConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AllowedHosts"] = "*",
                ["AllowedAdminHosts"] = "invalid-scalar",
                ["OAuth:AllowedRedirectUriPatterns"] = "*"
            })
            .Build();

        var scalarOpts = HaspraOptionsBinder.Bind(scalarConfig);
        Assert.Equal(defaults.AllowedHosts, scalarOpts.AllowedHosts);
        Assert.Equal(defaults.AllowedAdminHosts, scalarOpts.AllowedAdminHosts);
        Assert.Equal(defaults.OAuth.AllowedRedirectUriPatterns, scalarOpts.OAuth.AllowedRedirectUriPatterns);

        // Indexed env vars (AllowedHosts__0, AllowedHosts__2, AllowedHosts__10) replace defaults in numeric order
        var indexedConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AllowedHosts:10"] = "tenth.example.test",
                ["AllowedHosts:2"] = "second.example.test",
                ["AllowedHosts:0"] = "first.example.test"
            })
            .Build();

        var indexedOpts = HaspraOptionsBinder.Bind(indexedConfig);
        Assert.Equal(["first.example.test", "second.example.test", "tenth.example.test"], indexedOpts.AllowedHosts);
    }

    [Fact]
    public void Bind_AndLegacySqliteRow_DeduplicateCaseInsensitivelyPreservingFirstSeenOrder()
    {
        var opts = HaspraOptionsBinder.Bind(BuildJsonConfig("""
        {
          "allowedHosts": [" Custom.Test ", "custom.test", "SECOND.TEST", "   ", "second.test"],
          "workspaces": [
            {
              "alias": "dedup",
              "rootPath": "/tmp/dedup",
              "protectedBranches": ["Release", "  ", "release", "Hotfix", "HOTFIX"]
            }
          ]
        }
        """));

        Assert.Equal(["Custom.Test", "SECOND.TEST"], opts.AllowedHosts);
        Assert.Equal(["Release", "Hotfix"], Assert.Single(opts.Workspaces).ProtectedBranches);

        var legacyEntity = new WorkspaceEntity
        {
            Alias = "legacy",
            RootPath = "/tmp/legacy",
            ProtectedBranchesJson = """["main","master","production","MAIN"," master ",""]"""
        };
        Assert.Equal(["main", "master", "production"], legacyEntity.GetProtectedBranches());

        // AddHaspraCore registers PostConfigure<HaspraOptions>(opts => opts.Normalize())
        using var fixture = new TestWorkspaceFixture();
        using var sp = fixture.BuildServices(o =>
        {
            o.AllowedHosts = ["Alpha.Local", "alpha.local", " Beta.Local "];
        });
        var diOpts = sp.GetRequiredService<IOptions<HaspraOptions>>().Value;
        Assert.Equal(["Alpha.Local", "Beta.Local"], diOpts.AllowedHosts);
    }

    [Fact]
    public async Task DbFirstSchemaInitializer_SeedsCustomEmptyAndDefaultProtectedBranchesAccurately()
    {
        using var fixture = new TestWorkspaceFixture();
        var customDir = Path.Combine(fixture.TempRoot, "ws-custom");
        var emptyDir = Path.Combine(fixture.TempRoot, "ws-empty");
        var defaultDir = Path.Combine(fixture.TempRoot, "ws-default");
        Directory.CreateDirectory(customDir);
        Directory.CreateDirectory(emptyDir);
        Directory.CreateDirectory(defaultDir);

        using var sp = fixture.BuildServices(opts =>
        {
            opts.Workspaces =
            [
                new WorkspaceSeedOptions
                {
                    Alias = "ws-custom",
                    RootPath = customDir,
                    ProtectedBranches = ["release", "RELEASE", " staging "]
                },
                new WorkspaceSeedOptions
                {
                    Alias = "ws-empty",
                    RootPath = emptyDir,
                    ProtectedBranches = []
                },
                new WorkspaceSeedOptions
                {
                    Alias = "ws-default",
                    RootPath = defaultDir,
                    // Omitted ProtectedBranches keeps WorkspaceSeedOptions default initializer
                }
            ];
        });

        await sp.GetRequiredService<DbFirstSchemaInitializer>().InitializeAsync();

        var dbFactory = sp.GetRequiredService<IDbContextFactory<HaspraDbContext>>();
        await using var db = await dbFactory.CreateDbContextAsync();
        var rows = await db.Workspaces.AsNoTracking().ToDictionaryAsync(w => w.Alias);

        Assert.Equal(["release", "staging"], rows["ws-custom"].GetProtectedBranches());
        Assert.Equal("[]", rows["ws-empty"].ProtectedBranchesJson);
        Assert.Empty(rows["ws-empty"].GetProtectedBranches());
        Assert.Equal(["main", "master", "production"], rows["ws-default"].GetProtectedBranches());
    }

    [Fact]
    public void Bind_PartialNestedOAuthSection_PreservesRootAndDefaultRedirectUriPatterns()
    {
        var defaults = new HaspraOptions();

        // Case 1: flat-root defines custom AllowedRedirectUriPatterns; nested Haspra.oAuth only overrides accessTokenTtlHours
        var withRootPatterns = HaspraOptionsBinder.Bind(BuildJsonConfig("""
        {
          "oAuth": {
            "allowedRedirectUriPatterns": ["https://root-client.example/*"]
          },
          "Haspra": {
            "oAuth": {
              "accessTokenTtlHours": 12
            }
          }
        }
        """));

        Assert.Equal(12, withRootPatterns.OAuth.AccessTokenTtlHours);
        Assert.Equal(defaults.OAuth.RefreshTokenTtlDays, withRootPatterns.OAuth.RefreshTokenTtlDays);
        Assert.Equal(["https://root-client.example/*"], withRootPatterns.OAuth.AllowedRedirectUriPatterns);

        // Case 2: flat-root omits AllowedRedirectUriPatterns; nested Haspra.oAuth only overrides accessTokenTtlHours
        var withDefaultPatterns = HaspraOptionsBinder.Bind(BuildJsonConfig("""
        {
          "Haspra": {
            "oAuth": {
              "accessTokenTtlHours": 12
            }
          }
        }
        """));

        Assert.Equal(12, withDefaultPatterns.OAuth.AccessTokenTtlHours);
        Assert.Equal(defaults.OAuth.RefreshTokenTtlDays, withDefaultPatterns.OAuth.RefreshTokenTtlDays);
        Assert.Equal(defaults.OAuth.AllowedRedirectUriPatterns, withDefaultPatterns.OAuth.AllowedRedirectUriPatterns);
    }

    [Fact]
    public void Bind_WhitespaceOnlyAllowedAdminHosts_ReplacesDefaultsWithEmpty_AndFailsValidationClosed()
    {
        var opts = HaspraOptionsBinder.Bind(BuildJsonConfig("""
        {
          "allowedAdminHosts": ["  ", ""]
        }
        """));

        Assert.Empty(opts.AllowedAdminHosts);

        var validation = new HaspraOptionsValidator().Validate(null, opts);
        Assert.True(validation.Failed);
        Assert.Contains(validation.Failures!, f => f.Contains("AllowedAdminHosts", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SetupWizardCommand_ExistingConfigWithDuplicates_WritesDeduplicatedConfigJson()
    {
        using var fixture = new TestWorkspaceFixture();
        var cloudflaredDir = Path.Combine(fixture.TempRoot, "cloudflared");
        Directory.CreateDirectory(cloudflaredDir);

        await using var sp = fixture.BuildServices();
        var pathProvider = sp.GetRequiredService<IHaspraPathProvider>();
        var authService = sp.GetRequiredService<IBearerTokenAuthService>();
        var pathGuard = sp.GetRequiredService<IWorkspacePathGuard>();
        pathProvider.EnsureDirectoriesExist();

        var legacyConfigJson = JsonSerializer.Serialize(new
        {
            publicMcpUrl = "https://haspra.example.test/mcp",
            allowedHosts = new[] { "127.0.0.1", "localhost", "127.0.0.1", "LOCALHOST", " haspra.example.test ", "HASPRA.EXAMPLE.TEST" },
            allowedOrigins = new[] { "https://gemini.google.com", "HTTPS://GEMINI.GOOGLE.COM", "  " },
            allowedAdminHosts = new[] { "127.0.0.1:5101", "localhost:5101", "127.0.0.1:5101", " LOCALHOST:5101 ", "[::1]:5101" },
            oAuth = new
            {
                allowedRedirectUriPatterns = new[]
                {
                    "https://*.google.com/*",
                    "https://*.GOOGLE.com/*",
                    " http://127.0.0.1:*/* ",
                    "http://localhost:*/*",
                    "HTTP://LOCALHOST:*/*"
                }
            },
            workspaces = new[]
            {
                new
                {
                    alias = "demo",
                    rootPath = fixture.WorkspaceDir,
                    enabled = true,
                    policy = "AskApprove",
                    autoApproveOverride = "FollowGlobal",
                    protectedBranches = new[] { "main", "master", "production", "MAIN", " master ", "" }
                }
            }
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });

        await File.WriteAllTextAsync(pathProvider.ConfigFilePath, legacyConfigJson, new UTF8Encoding(false));

        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exit = await SetupWizardCommand.ExecuteAsync(
            ["setup", "--non-interactive", "--proxy", "1", "--skip-cloudflared-config"],
            pathProvider,
            authService,
            pathGuard,
            stdin: TextReader.Null,
            stdout: stdout,
            stderr: stderr,
            cloudflaredDirOverride: cloudflaredDir,
            ct: CancellationToken.None,
            homeDirOverride: fixture.TempRoot);

        Assert.Equal(0, exit);
        Assert.Equal(string.Empty, stderr.ToString());

        var saved = JsonSerializer.Deserialize<HaspraOptions>(
            await File.ReadAllTextAsync(pathProvider.ConfigFilePath),
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.NotNull(saved);

        Assert.Equal(["127.0.0.1", "localhost", "haspra.example.test"], saved.AllowedHosts);
        Assert.Equal(["https://gemini.google.com"], saved.AllowedOrigins);
        Assert.Equal(["127.0.0.1:5101", "localhost:5101", "[::1]:5101"], saved.AllowedAdminHosts);
        Assert.Equal(
            ["https://*.google.com/*", "http://127.0.0.1:*/*", "http://localhost:*/*"],
            saved.OAuth.AllowedRedirectUriPatterns);

        var ws = Assert.Single(saved.Workspaces);
        Assert.Equal("demo", ws.Alias);
        Assert.Equal(["main", "master", "production"], ws.ProtectedBranches);
    }
}

[Collection("HostEnvTests")]
public sealed class HaspraOptionsBindingE2ETests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _dataDir;
    private readonly string _workspaceDir;
    private readonly WebApplicationFactory<Program> _factory;

    public HaspraOptionsBindingE2ETests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "haspra-optbind-e2e-" + Guid.NewGuid().ToString("N")[..10]);
        _dataDir = Path.Combine(_tempRoot, "data");
        _workspaceDir = Path.Combine(_tempRoot, "workspace");
        Directory.CreateDirectory(_dataDir);
        Directory.CreateDirectory(_workspaceDir);

        var configJson = JsonSerializer.Serialize(new
        {
            allowedHosts = new[] { "custom.haspra.test" },
            allowedAdminHosts = new[] { "127.0.0.1:5101" },
            oAuth = new
            {
                allowedRedirectUriPatterns = new[] { "https://claude.ai/*" }
            },
            workspaces = new[]
            {
                new
                {
                    alias = "demo",
                    rootPath = _workspaceDir,
                    enabled = true,
                    policy = "AskApprove",
                    autoApproveOverride = "FollowGlobal",
                    protectedBranches = new[] { "release" }
                }
            }
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });

        File.WriteAllText(Path.Combine(_dataDir, "config.json"), configJson);

        Environment.SetEnvironmentVariable("HASPRA_DATA_DIR", _dataDir);
        _factory = new WebApplicationFactory<Program>();
    }

    [Fact]
    public async Task HostStartup_CustomConfigLists_ReplaceDefaultsAndEnforceRuntimeSecurity()
    {
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        // 1. IOptions<HaspraOptions> contains exact replaced lists (no default append)
        var boundOpts = _factory.Services.GetRequiredService<IOptions<HaspraOptions>>().Value;
        Assert.Equal(["custom.haspra.test"], boundOpts.AllowedHosts);
        Assert.Equal(["127.0.0.1:5101"], boundOpts.AllowedAdminHosts);
        Assert.Equal(["https://claude.ai/*"], boundOpts.OAuth.AllowedRedirectUriPatterns);
        Assert.Equal(["release"], Assert.Single(boundOpts.Workspaces).ProtectedBranches);

        // 2. GET /admin/api/state reflects replaced host.allowedHosts & workspace.protectedBranches
        using (var stateRes = await client.GetAsync("http://127.0.0.1:5101/admin/api/state"))
        {
            Assert.Equal(HttpStatusCode.OK, stateRes.StatusCode);
            using var doc = JsonDocument.Parse(await stateRes.Content.ReadAsStringAsync());

            var allowedHosts = doc.RootElement
                .GetProperty("host")
                .GetProperty("allowedHosts")
                .EnumerateArray()
                .Select(e => e.GetString()!)
                .ToList();
            Assert.Equal(["custom.haspra.test"], allowedHosts);

            var demoWs = Assert.Single(
                doc.RootElement.GetProperty("workspaces").EnumerateArray(),
                w => w.GetProperty("alias").GetString() == "demo");
            var branches = demoWs.GetProperty("protectedBranches")
                .EnumerateArray()
                .Select(e => e.GetString()!)
                .ToList();
            Assert.Equal(["release"], branches);
        }

        // 3. Port :5100 AllowedHosts runtime enforcement: custom host accepted (200), removed default 'localhost' rejected (400)
        using (var okMcpHost = await client.GetAsync("http://custom.haspra.test:5100/healthz"))
        {
            Assert.Equal(HttpStatusCode.OK, okMcpHost.StatusCode);
        }

        using (var blockedLocalhost = await client.GetAsync("http://localhost:5100/healthz"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, blockedLocalhost.StatusCode);
            Assert.Contains("AllowedHosts", await blockedLocalhost.Content.ReadAsStringAsync());
        }

        using (var blockedLoopback = await client.GetAsync("http://127.0.0.1:5100/healthz"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, blockedLoopback.StatusCode);
        }

        // 4. Port :5101 AllowedAdminHosts runtime enforcement: 127.0.0.1:5101 accepted (200), removed default 'localhost:5101' rejected (403)
        using (var okAdminHost = await client.GetAsync("http://127.0.0.1:5101/admin/api/health"))
        {
            Assert.Equal(HttpStatusCode.OK, okAdminHost.StatusCode);
        }

        using (var blockedAdminLocalhost = await client.GetAsync("http://localhost:5101/admin/api/health"))
        {
            Assert.Equal(HttpStatusCode.Forbidden, blockedAdminLocalhost.StatusCode);
        }

        // 5. OAuth21Service redirect_uri allowlist enforcement: removed default google.com rejected (400), configured claude.ai accepted (200)
        var authSvc = _factory.Services.GetRequiredService<BearerTokenAuthService>();
        var oauthSvc = _factory.Services.GetRequiredService<OAuth21Service>();
        oauthSvc.ResetRateLimiterForTesting();
        var rotated = await authSvc.RotateOAuthClientSecretAsync("revoke_now");
        var pkceChallenge = CreatePkceChallenge();

        var rejectedAuthorizeUrl =
            $"http://custom.haspra.test:5100/oauth/authorize?response_type=code&client_id={Uri.EscapeDataString(rotated.ClientId)}" +
            $"&redirect_uri={Uri.EscapeDataString("https://gemini.google.com/callback")}&scope=mcp%3Atools" +
            $"&code_challenge={Uri.EscapeDataString(pkceChallenge)}&code_challenge_method=S256";
        using (var blockedRedirectRes = await client.GetAsync(rejectedAuthorizeUrl))
        {
            Assert.Equal(HttpStatusCode.BadRequest, blockedRedirectRes.StatusCode);
            Assert.Contains("AllowedRedirectUriPatterns", await blockedRedirectRes.Content.ReadAsStringAsync());
        }

        var acceptedAuthorizeUrl =
            $"http://custom.haspra.test:5100/oauth/authorize?response_type=code&client_id={Uri.EscapeDataString(rotated.ClientId)}" +
            $"&redirect_uri={Uri.EscapeDataString("https://claude.ai/callback")}&scope=mcp%3Atools" +
            $"&code_challenge={Uri.EscapeDataString(pkceChallenge)}&code_challenge_method=S256";
        using (var allowedRedirectRes = await client.GetAsync(acceptedAuthorizeUrl))
        {
            Assert.Equal(HttpStatusCode.OK, allowedRedirectRes.StatusCode);
            Assert.Contains("Waiting for local approval", await allowedRedirectRes.Content.ReadAsStringAsync());
        }
    }

    private static string CreatePkceChallenge()
    {
        var verifierBytes = RandomNumberGenerator.GetBytes(32);
        var verifier = Convert.ToBase64String(verifierBytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var hash = SHA256.HashData(Encoding.ASCII.GetBytes(verifier));
        return Convert.ToBase64String(hash).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    public void Dispose()
    {
        _factory.Dispose();
        Environment.SetEnvironmentVariable("HASPRA_DATA_DIR", null);
        try { if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, recursive: true); } catch { }
    }
}
