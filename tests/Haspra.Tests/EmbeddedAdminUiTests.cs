using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Haspra.Core.Common;
using Haspra.Host.Endpoints;
using Haspra.Host.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Haspra.Tests;

[Collection("HostEnvTests")]
public sealed partial class EmbeddedAdminUiTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _dataDir;
    private readonly string _workspaceDir;
    private readonly WebApplicationFactory<Program> _factory;

    [GeneratedRegex(@"script-src\s+'self'\s+'nonce-([0-9a-f]+)'", RegexOptions.CultureInvariant)]
    private static partial Regex CspScriptNonceRegex();

    [GeneratedRegex(@"<meta\s+name=""haspra-csrf""\s+content=""([0-9a-f]+)""\s*/>", RegexOptions.CultureInvariant)]
    private static partial Regex CsrfMetaRegex();

    [GeneratedRegex(@"https?://[^\s""'<>`)]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HttpUrlRegex();

    public EmbeddedAdminUiTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "haspra-3a-ui-" + Guid.NewGuid().ToString("N")[..10]);
        _dataDir = Path.Combine(_tempRoot, "data");
        _workspaceDir = Path.Combine(_tempRoot, "workspace");
        Directory.CreateDirectory(_dataDir);
        Directory.CreateDirectory(_workspaceDir);

        var cfg = new HaspraOptions
        {
            SdlcBundlePath = null,
            Workspaces =
            [
                new WorkspaceSeedOptions
                {
                    Alias = "demo",
                    RootPath = _workspaceDir,
                    Enabled = true,
                    Policy = "AskApprove",
                    AutoApproveOverride = "FollowGlobal",
                    ProtectedBranches = ["main", "master", "production"]
                }
            ]
        };

        File.WriteAllText(
            Path.Combine(_dataDir, "config.json"),
            JsonSerializer.Serialize(cfg, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));

        Environment.SetEnvironmentVariable("HASPRA_DATA_DIR", _dataDir);
        _factory = new WebApplicationFactory<Program>();
    }

    [Fact]
    public async Task EmbeddedUi_HappyPath_Headers_NonceParity_AndCsrfValidation()
    {
        var client = _factory.CreateClient();
        var nonceProvider = _factory.Services.GetRequiredService<AdminNonceProvider>();

        using var res = await client.GetAsync("http://127.0.0.1:5101/");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("text/html; charset=utf-8", res.Content.Headers.ContentType?.ToString());

        Assert.Equal("nosniff", res.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.True(res.Headers.CacheControl?.NoStore);
        Assert.Equal("no-referrer", res.Headers.GetValues("Referrer-Policy").Single());
        Assert.Equal("same-origin", res.Headers.GetValues("Cross-Origin-Resource-Policy").Single());
        Assert.False(res.Headers.Contains("Access-Control-Allow-Origin"));

        var csp = res.Headers.GetValues("Content-Security-Policy").Single();
        var cspMatch = CspScriptNonceRegex().Match(csp);
        Assert.True(cspMatch.Success, $"CSP header missing script-src nonce: {csp}");
        var cspNonce = cspMatch.Groups[1].Value;
        Assert.Equal(nonceProvider.CspScriptNonce, cspNonce);

        var html = await res.Content.ReadAsStringAsync();
        Assert.Contains($"""<script type="module" src="/admin/assets/js/app.js" nonce="{cspNonce}"></script>""", html, StringComparison.Ordinal);
        Assert.DoesNotContain("crossorigin", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("""<meta name="haspra-mode" content="live" />""", html, StringComparison.Ordinal);

        var csrfMatch = CsrfMetaRegex().Match(html);
        Assert.True(csrfMatch.Success, "Embedded HTML missing injected haspra-csrf meta tag.");
        var extractedCsrf = csrfMatch.Groups[1].Value;
        Assert.Equal(nonceProvider.CsrfNonce, extractedCsrf);

        // Valid extracted CSRF token succeeds on POST /admin/api/controls/pause
        using (var pauseReq = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:5101/admin/api/controls/pause")
        {
            Content = new StringContent("""{"paused":true}""", Encoding.UTF8, "application/json")
        })
        {
            pauseReq.Headers.Add("X-Haspra-Csrf", extractedCsrf);
            using var pauseRes = await client.SendAsync(pauseReq);
            Assert.Equal(HttpStatusCode.OK, pauseRes.StatusCode);
            using var pauseDoc = JsonDocument.Parse(await pauseRes.Content.ReadAsStringAsync());
            Assert.True(pauseDoc.RootElement.GetProperty("isPaused").GetBoolean());
        }

        // Reset pause state cleanly
        using (var unpauseReq = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:5101/admin/api/controls/pause")
        {
            Content = new StringContent("""{"paused":false}""", Encoding.UTF8, "application/json")
        })
        {
            unpauseReq.Headers.Add("X-Haspra-Csrf", extractedCsrf);
            using var unpauseRes = await client.SendAsync(unpauseReq);
            Assert.Equal(HttpStatusCode.OK, unpauseRes.StatusCode);
        }

        // Stale / invalid CSRF token returns 403 CSRF_INVALID
        using (var staleReq = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:5101/admin/api/controls/pause")
        {
            Content = new StringContent("""{"paused":true}""", Encoding.UTF8, "application/json")
        })
        {
            staleReq.Headers.Add("X-Haspra-Csrf", "stale-csrf-nonce-after-restart");
            using var staleRes = await client.SendAsync(staleReq);
            Assert.Equal(HttpStatusCode.Forbidden, staleRes.StatusCode);
            using var errDoc = JsonDocument.Parse(await staleRes.Content.ReadAsStringAsync());
            Assert.Equal(HaspraErrorCodes.CsrfInvalid, errDoc.RootElement.GetProperty("errorCode").GetString());
        }
    }

    [Fact]
    public async Task EmbeddedUi_AvClean_ZeroPlaceholders_AndZeroExternalCdn()
    {
        var client = _factory.CreateClient();

        using var res = await client.GetAsync("http://127.0.0.1:5101/");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var html = await res.Content.ReadAsStringAsync();

        // Zero leftover placeholders
        Assert.DoesNotContain("content=\"mock\"", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("proto-csrf-nonce-20261215", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<script>", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("""<script type="module" src="/admin/assets/js/app.js"></script>""", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("crossorigin", html, StringComparison.OrdinalIgnoreCase);

        // Explicit 2-asset catalog allowlist (css/app.css, js/app.js)
        Assert.Equal(2, AdminApiEndpoints.EmbeddedAdminAssetCatalog.Count);
        Assert.Equal(
            ["css/app.css", "js/app.js"],
            AdminApiEndpoints.EmbeddedAdminAssetCatalog.Select(entry => entry.AssetPath).ToArray());

        // Zero mock / AV-triggering strings across HTML and every embedded CSS/JS asset
        string[] forbiddenTokens =
        [
            "MockHaspraClient",
            "simulator-bar",
            "btn-toggle-sim",
            "db-cli-client",
            "schema-drop",
            "outside-root",
            "example.invalid",
            "Sievra",
            "OldHelper"
        ];

        var assetBodies = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (assetPath, expectedContentType) in AdminApiEndpoints.EmbeddedAdminAssetCatalog)
        {
            using var assetRes = await client.GetAsync($"http://127.0.0.1:5101/admin/assets/{assetPath}");
            Assert.Equal(HttpStatusCode.OK, assetRes.StatusCode);
            Assert.Equal(expectedContentType, assetRes.Content.Headers.ContentType?.ToString());
            Assert.Equal("nosniff", assetRes.Headers.GetValues("X-Content-Type-Options").Single());
            Assert.True(assetRes.Headers.CacheControl?.NoStore);
            Assert.Equal("no-referrer", assetRes.Headers.GetValues("Referrer-Policy").Single());
            Assert.Equal("same-origin", assetRes.Headers.GetValues("Cross-Origin-Resource-Policy").Single());
            Assert.False(assetRes.Headers.Contains("Access-Control-Allow-Origin"));

            var body = await assetRes.Content.ReadAsStringAsync();
            Assert.False(string.IsNullOrWhiteSpace(body), $"Embedded asset '{assetPath}' must not be empty.");
            assetBodies[assetPath] = body;
        }

        foreach (var (_, content) in assetBodies.Prepend(new KeyValuePair<string, string>("index.html", html)))
        {
            foreach (var token in forbiddenTokens)
            {
                Assert.DoesNotContain(token, content, StringComparison.OrdinalIgnoreCase);
            }
        }

        // Zero external CDN / network URLs in index.html — only W3C SVG XML namespace for inline favicon permitted
        var htmlUrlMatches = HttpUrlRegex().Matches(html);
        Assert.NotEmpty(htmlUrlMatches);
        foreach (Match match in htmlUrlMatches)
        {
            Assert.Equal("http://www.w3.org/2000/svg", match.Value);
        }

        // Zero external CDN / network URLs in css/app.css — only Tailwind MIT license header URL permitted
        var cssBody = assetBodies["css/app.css"];
        foreach (Match match in HttpUrlRegex().Matches(cssBody))
        {
            Assert.Equal("https://tailwindcss.com", match.Value);
        }

        string[] forbiddenCssNetworkPatterns =
        [
            """@import url("http""",
            """@import url('http""",
            "url(http",
            """url("http""",
            """url('http"""
        ];
        foreach (var pattern in forbiddenCssNetworkPatterns)
        {
            Assert.DoesNotContain(pattern, cssBody, StringComparison.OrdinalIgnoreCase);
        }

        // Zero external CDN / network URLs in js/app.js — only W3C XML namespaces and Svelte 5 error-doc strings permitted
        var jsBody = assetBodies["js/app.js"];
        HashSet<string> allowedXmlNamespaces = new(StringComparer.Ordinal)
        {
            "http://www.w3.org/2000/svg",
            "http://www.w3.org/1999/xhtml",
            "http://www.w3.org/1999/xlink",
            "http://www.w3.org/1998/Math/MathML"
        };
        foreach (Match match in HttpUrlRegex().Matches(jsBody))
        {
            var isAllowed =
                allowedXmlNamespaces.Contains(match.Value) ||
                match.Value.StartsWith("https://svelte.dev/e/", StringComparison.Ordinal);
            Assert.True(isAllowed, $"Unexpected external URL in js/app.js: '{match.Value}'");
        }

        string[] forbiddenJsNetworkPatterns =
        [
            """fetch("http""",
            """fetch('http""",
            """EventSource("http""",
            """EventSource('http""",
            """src="http""",
            """href="http"""
        ];
        foreach (var pattern in forbiddenJsNetworkPatterns)
        {
            Assert.DoesNotContain(pattern, jsBody, StringComparison.OrdinalIgnoreCase);
        }

        // Required structural markers retained in HTML
        Assert.Contains("<html lang=\"en\"", html, StringComparison.Ordinal);
        Assert.Contains("data:image/svg+xml", html, StringComparison.Ordinal);
        Assert.Contains("id=\"app\"", html, StringComparison.Ordinal);
        Assert.Contains("href=\"/admin/assets/css/app.css\"", html, StringComparison.Ordinal);

        // Required structural, notification, SDLC bundle, and Gemini skill markers retained in compiled js/app.js
        string[] requiredJsMarkers =
        [
            "banner-csrf-expired",
            "btn-notify",
            "Notification",
            "haspra_notify_enabled",
            "btn-configure-sdlc",
            "dlg-sdlc-bundle",
            "btn-copy-gemini-skill",
            "btn-preview-gemini-skill",
            "dlg-gemini-skill",
            "gemini-skill-markdown",
            "/admin/api/settings/gemini-skill",
            "getGeminiSkillTemplate"
        ];
        foreach (var marker in requiredJsMarkers)
        {
            Assert.Contains(marker, jsBody, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task DualPort_McpExplicitAllowlist_AndAdminHostGuard()
    {
        var client = _factory.CreateClient();

        // Blocked on :5100 (explicit Spec §1 route allowlist)
        using (var rootOnMcp = await client.GetAsync("http://127.0.0.1:5100/"))
        {
            Assert.Equal(HttpStatusCode.NotFound, rootOnMcp.StatusCode);
            var body = await rootOnMcp.Content.ReadAsStringAsync();
            Assert.DoesNotContain("haspra-csrf", body, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("<html", body, StringComparison.OrdinalIgnoreCase);
        }

        string[] blockedMcpPaths =
        [
            "/admin/api/state",
            "/admin/api/settings/gemini-skill",
            "/admin/assets/js/app.js",
            "/admin/assets/css/app.css",
            "/admin/assets/js/main.js",
            "/admin/assets/css/tokens.css",
            "/unknown",
            "/mcp-evil",
            "/healthz-evil"
        ];
        foreach (var path in blockedMcpPaths)
        {
            using var blockedRes = await client.GetAsync($"http://127.0.0.1:5100{path}");
            Assert.Equal(HttpStatusCode.NotFound, blockedRes.StatusCode);
        }

        // Unlisted / legacy / empty / traversal asset paths blocked on :5101 (404)
        string[] blockedAdminAssetPaths =
        [
            "/admin/assets",
            "/admin/assets/",
            "/admin/assets/index.html",
            "/admin/assets/js/main.js",
            "/admin/assets/css/tokens.css",
            "/admin/assets/js/nonexistent.js",
            "/admin/assets/..%2Findex.html",
            "/admin/assets/js/../../Program.cs"
        ];
        foreach (var path in blockedAdminAssetPaths)
        {
            using var blockedAssetRes = await client.GetAsync($"http://127.0.0.1:5101{path}");
            Assert.Equal(HttpStatusCode.NotFound, blockedAssetRes.StatusCode);
        }

        // Cross-site subresource requests to /admin/assets/* blocked on :5101 (403), while direct navigation to / stays allowed (200)
        foreach (var assetPath in new[] { "/admin/assets/css/app.css", "/admin/assets/js/app.js" })
        {
            using var crossSiteAssetReq = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:5101{assetPath}");
            crossSiteAssetReq.Headers.Add("Sec-Fetch-Site", "cross-site");
            using var crossSiteAssetRes = await client.SendAsync(crossSiteAssetReq);
            Assert.Equal(HttpStatusCode.Forbidden, crossSiteAssetRes.StatusCode);
        }

        using (var crossSiteRootReq = new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1:5101/"))
        {
            crossSiteRootReq.Headers.Add("Sec-Fetch-Site", "cross-site");
            using var crossSiteRootRes = await client.SendAsync(crossSiteRootReq);
            Assert.Equal(HttpStatusCode.OK, crossSiteRootRes.StatusCode);
        }

        // Allowed on :5100
        using (var healthz = await client.GetAsync("http://127.0.0.1:5100/healthz"))
        {
            Assert.Equal(HttpStatusCode.OK, healthz.StatusCode);
            var body = await healthz.Content.ReadAsStringAsync();
            Assert.Equal("""{"status":"ok"}""", body);
        }

        string[] allowedDiscoveryPaths =
        [
            "/.well-known/oauth-protected-resource",
            "/.well-known/oauth-protected-resource/mcp",
            "/.well-known/oauth-authorization-server"
        ];
        foreach (var path in allowedDiscoveryPaths)
        {
            using var discoveryRes = await client.GetAsync($"http://127.0.0.1:5100{path}");
            Assert.Equal(HttpStatusCode.OK, discoveryRes.StatusCode);
        }

        // Disallowed Host header on :5101 GET / and GET /admin/assets/* -> 403 Forbidden
        foreach (var adminPath in new[] { "/", "/admin/assets/js/app.js" })
        {
            using var evilHostReq = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:5101{adminPath}");
            evilHostReq.Headers.Host = "evil.example.com:5101";
            using var evilHostRes = await client.SendAsync(evilHostReq);
            Assert.Equal(HttpStatusCode.Forbidden, evilHostRes.StatusCode);
            var evilBody = await evilHostRes.Content.ReadAsStringAsync();
            Assert.DoesNotContain("haspra-csrf", evilBody, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task AdminApi_HealthPhase3_StateContract_WorkspaceFullDtoPut_AndEmptySessionScopeRejection()
    {
        var client = _factory.CreateClient();
        var csrf = _factory.Services.GetRequiredService<AdminNonceProvider>().CsrfNonce;

        // 1. GET /admin/api/health -> phase == 3 and version == HaspraVersion.DisplayVersion
        using (var healthRes = await client.GetAsync("http://127.0.0.1:5101/admin/api/health"))
        {
            Assert.Equal(HttpStatusCode.OK, healthRes.StatusCode);
            using var healthDoc = JsonDocument.Parse(await healthRes.Content.ReadAsStringAsync());
            Assert.Equal("ok", healthDoc.RootElement.GetProperty("status").GetString());
            Assert.Equal(3, healthDoc.RootElement.GetProperty("phase").GetInt32());
            Assert.Equal("X-Haspra-Csrf", healthDoc.RootElement.GetProperty("csrfHeader").GetString());
            Assert.Equal(HaspraVersion.DisplayVersion, healthDoc.RootElement.GetProperty("version").GetString());
        }

        // 1b. ResolveAdminProbeEndpoint honors HASPRA_DATA_DIR environment variable when override is omitted
        Assert.Equal(new Uri("http://127.0.0.1:5101"), Haspra.Host.Cli.ServiceManagerCommand.ResolveAdminProbeEndpoint());

        // 2. GET /admin/api/state -> verify all expected top-level contract keys
        using (var stateRes = await client.GetAsync("http://127.0.0.1:5101/admin/api/state"))
        {
            Assert.Equal(HttpStatusCode.OK, stateRes.StatusCode);
            using var stateDoc = JsonDocument.Parse(await stateRes.Content.ReadAsStringAsync());
            var root = stateDoc.RootElement;
            string[] expectedKeys =
            [
                "host",
                "mode",
                "pendingApprovals",
                "activeProcesses",
                "sessionRules",
                "workspaces",
                "tokenStatus",
                "hardGuardrails",
                "auditLogs"
            ];
            foreach (var key in expectedKeys)
            {
                Assert.True(root.TryGetProperty(key, out _), $"Bootstrap state missing expected key '{key}'.");
            }
        }

        // 3. Full-DTO PUT /admin/api/workspaces/{alias} preserves protectedBranches while updating fields
        using (var fullPutReq = new HttpRequestMessage(HttpMethod.Put, "http://127.0.0.1:5101/admin/api/workspaces/demo")
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new
                {
                    rootPath = _workspaceDir,
                    enabled = false,
                    policy = "ReadOnly",
                    autoApproveOverride = "AlwaysAsk",
                    protectedBranches = new[] { "main", "master", "production" }
                }, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
                Encoding.UTF8,
                "application/json")
        })
        {
            fullPutReq.Headers.Add("X-Haspra-Csrf", csrf);
            using var fullPutRes = await client.SendAsync(fullPutReq);
            Assert.Equal(HttpStatusCode.OK, fullPutRes.StatusCode);
            using var putDoc = JsonDocument.Parse(await fullPutRes.Content.ReadAsStringAsync());
            var ws = putDoc.RootElement;
            Assert.False(ws.GetProperty("enabled").GetBoolean());
            Assert.Equal("ReadOnly", ws.GetProperty("policy").GetString());
            Assert.Equal("AlwaysAsk", ws.GetProperty("autoApproveOverride").GetString());
            var branches = ws.GetProperty("protectedBranches")
                .EnumerateArray()
                .Select(e => e.GetString() ?? string.Empty)
                .ToArray();
            Assert.Equal(["main", "master", "production"], branches);
        }

        // 4. Partial PUT without rootPath fails 400 VALIDATION_FAILED
        using (var partialPutReq = new HttpRequestMessage(HttpMethod.Put, "http://127.0.0.1:5101/admin/api/workspaces/demo")
        {
            Content = new StringContent(
                """{"enabled":true,"policy":"AskApprove"}""",
                Encoding.UTF8,
                "application/json")
        })
        {
            partialPutReq.Headers.Add("X-Haspra-Csrf", csrf);
            using var partialPutRes = await client.SendAsync(partialPutReq);
            Assert.Equal(HttpStatusCode.BadRequest, partialPutRes.StatusCode);
            using var errDoc = JsonDocument.Parse(await partialPutRes.Content.ReadAsStringAsync());
            Assert.Equal(HaspraErrorCodes.ValidationFailed, errDoc.RootElement.GetProperty("errorCode").GetString());
        }

        // 5. ResolveApproval with decision="session" on empty sessionScopeOptions returns 400 VALIDATION_FAILED
        var gate = _factory.Services.GetRequiredService<IApprovalGateService>();
        var waitTask = gate.WaitForApprovalAsync(new ApprovalRequestSpec(
            RequestId: "req-empty-scope",
            Tool: "apply_edits",
            Workspace: "demo",
            Branch: "feature/test",
            HighRisk: true,
            HighRiskReason: "File deletion requires manual approval",
            SessionScopeOptions: []));

        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (gate.GetPendingApprovals().Count == 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(15);
        }

        var pending = Assert.Single(gate.GetPendingApprovals());
        using (var sessionResolveReq = new HttpRequestMessage(
            HttpMethod.Post,
            $"http://127.0.0.1:5101/admin/api/approvals/{pending.Id}/resolve")
        {
            Content = new StringContent("""{"decision":"session"}""", Encoding.UTF8, "application/json")
        })
        {
            sessionResolveReq.Headers.Add("X-Haspra-Csrf", csrf);
            using var sessionResolveRes = await client.SendAsync(sessionResolveReq);
            Assert.Equal(HttpStatusCode.BadRequest, sessionResolveRes.StatusCode);
            using var errDoc = JsonDocument.Parse(await sessionResolveRes.Content.ReadAsStringAsync());
            Assert.Equal(HaspraErrorCodes.ValidationFailed, errDoc.RootElement.GetProperty("errorCode").GetString());
        }

        // Reject cleanly so background waitTask finishes immediately
        using (var rejectReq = new HttpRequestMessage(
            HttpMethod.Post,
            $"http://127.0.0.1:5101/admin/api/approvals/{pending.Id}/resolve")
        {
            Content = new StringContent("""{"decision":"reject","reason":"cleanup"}""", Encoding.UTF8, "application/json")
        })
        {
            rejectReq.Headers.Add("X-Haspra-Csrf", csrf);
            using var rejectRes = await client.SendAsync(rejectReq);
            Assert.Equal(HttpStatusCode.OK, rejectRes.StatusCode);
        }

        var outcome = await waitTask;
        Assert.True(outcome.IsFailure);
    }

    [Fact]
    public void EmbeddedAdminAssetCatalog_ManifestMapping_HandlesHyphenatedFolders_AndMatchesAllEmbeddedAssets()
    {
        Assert.Equal(2, AdminApiEndpoints.EmbeddedAdminAssetCatalog.Count);
        Assert.Equal("css.app.css", AdminApiEndpoints.ToEmbeddedResourceDotPath("css/app.css"));
        Assert.Equal("js.app.js", AdminApiEndpoints.ToEmbeddedResourceDotPath("js/app.js"));
        Assert.Equal("js.api-client.js", AdminApiEndpoints.ToEmbeddedResourceDotPath("js/api-client.js"));
        Assert.Equal("js.ui.header-banners.js", AdminApiEndpoints.ToEmbeddedResourceDotPath("js/ui/header-banners.js"));
        Assert.Equal("js.ui_modals.audit-drawer.js", AdminApiEndpoints.ToEmbeddedResourceDotPath("js/ui-modals/audit-drawer.js"));
        Assert.Equal("js.ui_modals.audit-drawer.js", AdminApiEndpoints.ToEmbeddedResourceDotPath("/js/ui-modals/audit-drawer.js"));

        var assembly = typeof(AdminApiEndpoints).Assembly;
        var actualCssJsResources = assembly
            .GetManifestResourceNames()
            .Where(name =>
                name.EndsWith(".css", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith(".js", StringComparison.OrdinalIgnoreCase))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        var expectedResources = AdminApiEndpoints.EmbeddedAdminAssetCatalog
            .Select(entry => $"Haspra.Host.wwwroot.{AdminApiEndpoints.ToEmbeddedResourceDotPath(entry.AssetPath)}")
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        Assert.NotEmpty(actualCssJsResources);
        Assert.Equal(expectedResources, actualCssJsResources);
    }

    [Fact]
    public void EmbeddedSkillTemplateProvider_LoadsBundleAgnosticCanonicalTemplate_MatchingDocsSource()
    {
        var markdown = EmbeddedSkillTemplateProvider.GetGeminiWorkspaceSkillMarkdown();

        Assert.False(string.IsNullOrWhiteSpace(markdown));
        Assert.Contains("name: haspra-workspace-lead", markdown, StringComparison.Ordinal);
        Assert.Contains("description:", markdown, StringComparison.Ordinal);
        Assert.Contains("list_workspaces", markdown, StringComparison.Ordinal);
        Assert.Contains("load_sdlc_context(category: \"catalog\")", markdown, StringComparison.Ordinal);
        Assert.Contains("silent_skip", markdown, StringComparison.Ordinal);
        Assert.Contains("batch_search", markdown, StringComparison.Ordinal);
        Assert.Contains("quick_outline", markdown, StringComparison.Ordinal);
        Assert.Contains("read_slices", markdown, StringComparison.Ordinal);
        Assert.Contains("apply_edits", markdown, StringComparison.Ordinal);
        Assert.Contains("run_checks", markdown, StringComparison.Ordinal);

        // Must remain 100% bundle-agnostic and free of local machine paths
        Assert.DoesNotContain("antigravity-custom-agents", markdown, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ENGINEERING_RULES", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("file:///", markdown, StringComparison.OrdinalIgnoreCase);

        // Verify parity with canonical docs/skills/haspra-workspace-lead.md when running inside repo tree
        var probe = new DirectoryInfo(AppContext.BaseDirectory);
        string? repoDocsTemplate = null;
        while (probe is not null)
        {
            var candidate = Path.Combine(probe.FullName, "docs", "skills", EmbeddedSkillTemplateProvider.TemplateFileName);
            if (File.Exists(candidate))
            {
                repoDocsTemplate = candidate;
                break;
            }

            probe = probe.Parent;
        }

        Assert.NotNull(repoDocsTemplate);
        var diskContent = File.ReadAllText(repoDocsTemplate!, Encoding.UTF8);
        Assert.Equal(
            diskContent.Replace("\r\n", "\n", StringComparison.Ordinal),
            markdown.Replace("\r\n", "\n", StringComparison.Ordinal));
    }

    public void Dispose()
    {
        _factory.Dispose();
        Environment.SetEnvironmentVariable("HASPRA_DATA_DIR", null);
        try { if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, recursive: true); } catch { }
    }
}
