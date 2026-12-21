using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Haspra.Core.Common;
using Haspra.Core.Data;
using Haspra.Host.Authentication;
using Haspra.Host.Middleware;
using Haspra.Host.Services;
using Haspra.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace Haspra.Tests;

[Collection("HostEnvTests")]
public sealed class DualPortAndAuthTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _tempDataDir;
    private readonly string _tempWorkspaceDir;
    private readonly string _tempSdlcDir;
    private readonly WebApplicationFactory<Program> _factory;

    public DualPortAndAuthTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "haspra-host-test-" + Guid.NewGuid().ToString("N")[..10]);
        _tempDataDir = Path.Combine(_tempRoot, "data");
        _tempWorkspaceDir = Path.Combine(_tempRoot, "workspace");
        _tempSdlcDir = Path.Combine(_tempRoot, "sdlc");

        Directory.CreateDirectory(_tempDataDir);
        Directory.CreateDirectory(_tempWorkspaceDir);
        Directory.CreateDirectory(Path.Combine(_tempWorkspaceDir, "src"));
        Directory.CreateDirectory(Path.Combine(_tempSdlcDir, "rules"));

        File.WriteAllText(Path.Combine(_tempWorkspaceDir, "src", "Hello.cs"), """
            namespace E2E;
            public sealed class EchoService
            {
                public string Ping() => "pong";
            }
            """);
        File.WriteAllText(Path.Combine(_tempWorkspaceDir, ".env"), "SECRET=do-not-read");
        File.WriteAllText(Path.Combine(_tempSdlcDir, "rules", "SAMPLE_RULE.md"), "# Sample Rule\nFollow DB-first.");

        // Initialize workspace as a real Git repository so git_status_diff works E2E
        RunGit(_tempWorkspaceDir, "init", "-b", "feature/e2e");
        RunGit(_tempWorkspaceDir, "config", "user.email", "e2e@haspra.local");
        RunGit(_tempWorkspaceDir, "config", "user.name", "Haspra E2E");
        RunGit(_tempWorkspaceDir, "add", "src/Hello.cs");
        RunGit(_tempWorkspaceDir, "commit", "-m", "initial");

        // Write flat config.json before starting WebApplicationFactory
        var cfg = new HaspraOptions
        {
            AllowedOrigins = ["https://trusted.example"],
            SdlcBundlePath = _tempSdlcDir,
            Workspaces =
            [
                new WorkspaceSeedOptions
                {
                    Alias = "demo",
                    RootPath = _tempWorkspaceDir,
                    Enabled = true,
                    Policy = "AskApprove",
                    AutoApproveOverride = "FollowGlobal",
                    ProtectedBranches = ["main", "master", "production"]
                }
            ]
        };
        File.WriteAllText(
            Path.Combine(_tempDataDir, "config.json"),
            JsonSerializer.Serialize(cfg, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));

        Environment.SetEnvironmentVariable("HASPRA_DATA_DIR", _tempDataDir);
        _factory = new WebApplicationFactory<Program>();
    }

    [Fact]
    public async Task McpPort_Healthz_Discovery_AndAdmin404()
    {
        var client = _factory.CreateClient();

        var health = await client.GetAsync("http://127.0.0.1:5100/healthz");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        Assert.Contains("\"status\":\"ok\"", await health.Content.ReadAsStringAsync());

        var pr = await client.GetAsync("http://127.0.0.1:5100/.well-known/oauth-protected-resource");
        Assert.Equal(HttpStatusCode.OK, pr.StatusCode);
        Assert.Contains("authorization_servers", await pr.Content.ReadAsStringAsync());

        var prMcp = await client.GetAsync("http://127.0.0.1:5100/.well-known/oauth-protected-resource/mcp");
        Assert.Equal(HttpStatusCode.OK, prMcp.StatusCode);
        Assert.Contains("authorization_servers", await prMcp.Content.ReadAsStringAsync());

        var asMeta = await client.GetAsync("http://127.0.0.1:5100/.well-known/oauth-authorization-server");
        Assert.Equal(HttpStatusCode.OK, asMeta.StatusCode);
        var asBody = await asMeta.Content.ReadAsStringAsync();
        Assert.Contains("S256", asBody);
        Assert.DoesNotContain("/oauth/register", asBody);

        var adminOnMcp = await client.GetAsync("http://127.0.0.1:5100/admin/api/health");
        Assert.Equal(HttpStatusCode.NotFound, adminOnMcp.StatusCode);
    }

    [Fact]
    public async Task McpPort_Bearer401_Rfc9728Header_RateLimit429_CfIpWithXff_AndDualAuth()
    {
        var client = _factory.CreateClient();
        _factory.Services.GetRequiredService<AuthFailureRateLimiter>().Reset();

        // 1. Missing token with BOTH X-Forwarded-For and CF-Connecting-IP -> 401 + RFC 9728 header
        using var unauthReq = BuildMcpRequest("""{"jsonrpc":"2.0","id":1,"method":"ping"}""");
        unauthReq.Headers.Add("X-Forwarded-For", "198.51.100.55");
        unauthReq.Headers.Add("CF-Connecting-IP", "203.0.113.10");
        var unauthRes = await client.SendAsync(unauthReq);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthRes.StatusCode);
        Assert.Contains("resource_metadata=", unauthRes.Headers.WwwAuthenticate.ToString());

        // 2. 10 more failures from same CF-Connecting-IP (even with changing X-Forwarded-For) -> 11th triggers 429
        HttpResponseMessage? lastRes = null;
        for (var i = 0; i < 10; i++)
        {
            using var req = BuildMcpRequest("""{"jsonrpc":"2.0","id":1,"method":"ping"}""", bearerToken: "haspra_live_invalid");
            req.Headers.Add("X-Forwarded-For", $"198.51.100.{60 + i}");
            req.Headers.Add("CF-Connecting-IP", "203.0.113.10");
            lastRes = await client.SendAsync(req);
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, lastRes!.StatusCode);
        Assert.Equal("60", lastRes.Headers.GetValues("Retry-After").First());

        // 3. Unregistered Origin -> 403
        using var badOriginReq = BuildMcpRequest("""{"jsonrpc":"2.0","id":1,"method":"ping"}""", origin: "https://evil.example");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(badOriginReq)).StatusCode);

        // 4. Dual-Auth: Static PAT (haspra_live_*) + registered Origin -> 200 OK
        var authSvc = _factory.Services.GetRequiredService<BearerTokenAuthService>();
        var staticPat = BearerTokenAuthService.GenerateToken("haspra_live_", 32);
        await authSvc.RotateStaticTokenForTestingAsync(staticPat, keepPreviousWithGrace: false);

        using var patReq = BuildMcpRequest("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", bearerToken: staticPat, origin: "https://trusted.example");
        patReq.Headers.Add("CF-Connecting-IP", "198.51.100.7");
        var patRes = await client.SendAsync(patReq);
        Assert.Equal(HttpStatusCode.OK, patRes.StatusCode);

        // 5. Dual-Auth: OAuth Access Token (haspra_at_*) + absent Origin -> 200 OK
        var oauthAt = BearerTokenAuthService.GenerateToken("haspra_at_", 32);
        var oauthRt = BearerTokenAuthService.GenerateToken("haspra_rt_", 32);
        await authSvc.AddOAuthSessionForTestingOrFlowAsync(oauthAt, oauthRt, "gemini.google.com");

        using var oauthReq = BuildMcpRequest("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""", bearerToken: oauthAt);
        oauthReq.Headers.Add("CF-Connecting-IP", "198.51.100.8");
        var oauthRes = await client.SendAsync(oauthReq);
        Assert.Equal(HttpStatusCode.OK, oauthRes.StatusCode);
        var toolsDoc = await ParseMcpJsonRpcAsync(oauthRes);
        var toolsArray = toolsDoc.RootElement.GetProperty("result").GetProperty("tools");
        Assert.Equal(8, toolsArray.GetArrayLength());

        // Every tool must expose rich JSON schema generated by ModelContextProtocol.AspNetCore
        foreach (var tool in toolsArray.EnumerateArray())
        {
            Assert.True(tool.TryGetProperty("name", out _));
            Assert.True(tool.TryGetProperty("description", out _));
            Assert.True(tool.TryGetProperty("inputSchema", out var schema));
            Assert.Equal("object", schema.GetProperty("type").GetString());
        }
    }

    [Fact]
    public async Task McpPort_EndToEnd_CallsAll6ReadOnlyTools_RecordsAudit_AndReturnsStructuredIsError()
    {
        var client = _factory.CreateClient();
        var authSvc = _factory.Services.GetRequiredService<BearerTokenAuthService>();
        var pat = BearerTokenAuthService.GenerateToken("haspra_live_", 32);
        await authSvc.RotateStaticTokenForTestingAsync(pat, keepPreviousWithGrace: false);

        // 1. initialize (includes bundle-agnostic ServerInstructions)
        using var initRes = await client.SendAsync(BuildMcpRequest(
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-03-26","capabilities":{},"clientInfo":{"name":"xunit","version":"1.0"}}}""",
            bearerToken: pat));
        Assert.Equal(HttpStatusCode.OK, initRes.StatusCode);
        using var initDoc = await ParseMcpJsonRpcAsync(initRes);
        var initResult = initDoc.RootElement.GetProperty("result");
        Assert.Equal("haspra", initResult.GetProperty("serverInfo").GetProperty("name").GetString());
        var serverInstructions = initResult.GetProperty("instructions").GetString();
        Assert.False(string.IsNullOrWhiteSpace(serverInstructions));
        Assert.Contains("load_sdlc_context", serverInstructions, StringComparison.Ordinal);
        Assert.Contains("catalog", serverInstructions, StringComparison.Ordinal);
        Assert.DoesNotContain("antigravity-custom-agents", serverInstructions, StringComparison.OrdinalIgnoreCase);

        // 1b. tools/list verifies load_sdlc_context requires category while name is optional
        using var toolsListRes = await client.SendAsync(BuildMcpRequest(
            """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""",
            bearerToken: pat));
        Assert.Equal(HttpStatusCode.OK, toolsListRes.StatusCode);
        using var toolsListDoc = await ParseMcpJsonRpcAsync(toolsListRes);
        var loadSdlcTool = toolsListDoc.RootElement
            .GetProperty("result")
            .GetProperty("tools")
            .EnumerateArray()
            .Single(t => t.GetProperty("name").GetString() == "load_sdlc_context");
        var requiredProps = loadSdlcTool
            .GetProperty("inputSchema")
            .GetProperty("required")
            .EnumerateArray()
            .Select(e => e.GetString())
            .ToArray();
        Assert.Contains("category", requiredProps);
        Assert.DoesNotContain("name", requiredProps);

        // 2. Call all 6 read-only tools over HTTP POST /mcp
        var (wsErr, wsText) = await CallMcpToolAsync(client, pat, "list_workspaces", new { });
        Assert.False(wsErr);
        Assert.Contains("\"alias\":\"demo\"", wsText);
        Assert.Contains("\"currentBranch\":\"feature/e2e\"", wsText);

        var (searchErr, searchText) = await CallMcpToolAsync(client, pat, "batch_search", new
        {
            workspace = "demo",
            queries = new[] { new { type = "text", pattern = "EchoService" } }
        });
        Assert.False(searchErr);
        Assert.Contains("EchoService", searchText);

        var (outlineErr, outlineText) = await CallMcpToolAsync(client, pat, "quick_outline", new
        {
            workspace = "demo",
            paths = new[] { "src/Hello.cs" }
        });
        Assert.False(outlineErr);
        Assert.Contains("EchoService", outlineText);
        Assert.Contains("Ping", outlineText);

        var (sliceErr, sliceText) = await CallMcpToolAsync(client, pat, "read_slices", new
        {
            workspace = "demo",
            slices = new[] { new { path = "src/Hello.cs", startLine = 1, endLine = 5 } }
        });
        Assert.False(sliceErr);
        Assert.Contains("pong", sliceText);

        var (gitErr, gitText) = await CallMcpToolAsync(client, pat, "git_status_diff", new
        {
            workspace = "demo",
            mode = "status"
        });
        Assert.False(gitErr);
        Assert.Contains("feature/e2e", gitText);

        var (catalogErr, catalogText) = await CallMcpToolAsync(client, pat, "load_sdlc_context", new
        {
            category = "catalog"
        });
        Assert.False(catalogErr);
        using (var catalogJson = JsonDocument.Parse(catalogText))
        {
            Assert.Equal("catalog", catalogJson.RootElement.GetProperty("status").GetString());
            var rules = catalogJson.RootElement.GetProperty("rules").EnumerateArray().Select(e => e.GetString()).ToArray();
            Assert.Contains("SAMPLE_RULE", rules);
            Assert.False(catalogJson.RootElement.GetProperty("hasVerifyGate").GetBoolean());
        }

        var (sdlcErr, sdlcText) = await CallMcpToolAsync(client, pat, "load_sdlc_context", new
        {
            category = "rule",
            name = "SAMPLE_RULE"
        });
        Assert.False(sdlcErr);
        Assert.Contains("Follow DB-first", sdlcText);

        // 3. Structured error via CallToolResult { IsError = true } for Gate 2 SECRET_DENIED
        var (secretErr, secretText) = await CallMcpToolAsync(client, pat, "read_slices", new
        {
            workspace = "demo",
            slices = new[] { new { path = ".env", startLine = 1, endLine = 5 } }
        });
        Assert.True(secretErr);
        using (var errJson = JsonDocument.Parse(secretText))
        {
            Assert.Equal(HaspraErrorCodes.SecretDenied, errJson.RootElement.GetProperty("errorCode").GetString());
            Assert.Equal(2, errJson.RootElement.GetProperty("gate").GetInt32());
        }

        // 4. Pause switch via Admin API (:5101) -> MCP tool returns structured HASPRA_PAUSED
        var csrfNonce = _factory.Services.GetRequiredService<AdminNonceProvider>().CsrfNonce;
        using var pauseReq = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:5101/admin/api/controls/pause")
        {
            Content = new StringContent("""{"paused":true}""", Encoding.UTF8, "application/json")
        };
        pauseReq.Headers.Add("X-Haspra-Csrf", csrfNonce);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(pauseReq)).StatusCode);

        var (pausedErr, pausedText) = await CallMcpToolAsync(client, pat, "list_workspaces", new { });
        Assert.True(pausedErr);
        using (var errJson = JsonDocument.Parse(pausedText))
        {
            Assert.Equal(HaspraErrorCodes.HaspraPaused, errJson.RootElement.GetProperty("errorCode").GetString());
            Assert.Equal(1, errJson.RootElement.GetProperty("gate").GetInt32());
        }

        // 5. Verify SQLite audit_entries recorded all 6 ALLOWED tools + BLOCKED calls
        var dbFactory = _factory.Services.GetRequiredService<IDbContextFactory<HaspraDbContext>>();
        await using var db = await dbFactory.CreateDbContextAsync();
        var entries = await db.AuditEntries.AsNoTracking().ToListAsync();
        Assert.Contains(entries, e => e.Tool == "list_workspaces" && e.Decision == "ALLOWED");
        Assert.Contains(entries, e => e.Tool == "batch_search" && e.Decision == "ALLOWED");
        Assert.Contains(entries, e => e.Tool == "quick_outline" && e.Decision == "ALLOWED");
        Assert.Contains(entries, e => e.Tool == "read_slices" && e.Decision == "ALLOWED");
        Assert.Contains(entries, e => e.Tool == "git_status_diff" && e.Decision == "ALLOWED");
        Assert.Contains(entries, e => e.Tool == "load_sdlc_context" && e.Decision == "ALLOWED");
        Assert.Contains(entries, e => e.Tool == "read_slices" && e.Decision == "BLOCKED" && e.ErrorCode == HaspraErrorCodes.SecretDenied);
        Assert.Contains(entries, e => e.Tool == "list_workspaces" && e.Decision == "BLOCKED" && e.ErrorCode == HaspraErrorCodes.HaspraPaused);
    }

    [Fact]
    public async Task AdminPort_RejectsDnsRebinding_CrossSite_CrossOrigin_MissingCsrf_BadContentType_AndEmitsZeroCors()
    {
        var client = _factory.CreateClient();
        var nonce = _factory.Services.GetRequiredService<AdminNonceProvider>().CsrfNonce;

        var okGetRes = await client.GetAsync("http://127.0.0.1:5101/admin/api/health");
        Assert.Equal(HttpStatusCode.OK, okGetRes.StatusCode);
        Assert.False(okGetRes.Headers.Contains("Access-Control-Allow-Origin"));
        Assert.Equal("nosniff", okGetRes.Headers.GetValues("X-Content-Type-Options").First());
        Assert.True(okGetRes.Headers.CacheControl?.NoStore);
        Assert.Equal("no-referrer", okGetRes.Headers.GetValues("Referrer-Policy").First());
        Assert.Contains("frame-ancestors 'none'", okGetRes.Headers.GetValues("Content-Security-Policy").First());

        using var evilHost = new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1:5101/admin/api/health");
        evilHost.Headers.Host = "evil.attacker.test:5101";
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(evilHost)).StatusCode);

        using var crossSite = new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1:5101/admin/api/health");
        crossSite.Headers.Add("Sec-Fetch-Site", "cross-site");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(crossSite)).StatusCode);

        using var crossOriginPost = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:5101/admin/api/controls/pause")
        {
            Content = new StringContent("""{"paused":true}""", Encoding.UTF8, "application/json")
        };
        crossOriginPost.Headers.Add("Origin", "https://evil.example");
        crossOriginPost.Headers.Add("X-Haspra-Csrf", nonce);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(crossOriginPost)).StatusCode);

        using var noCsrf = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:5101/admin/api/controls/pause")
        {
            Content = new StringContent("""{"paused":true}""", Encoding.UTF8, "application/json")
        };
        var noCsrfRes = await client.SendAsync(noCsrf);
        Assert.Equal(HttpStatusCode.Forbidden, noCsrfRes.StatusCode);
        Assert.Contains(HaspraErrorCodes.CsrfInvalid, await noCsrfRes.Content.ReadAsStringAsync());

        // Non-JSON fixed-length Content-Type -> 415
        using var badCt = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:5101/admin/api/controls/pause")
        {
            Content = new StringContent("""{"paused":true}""", Encoding.UTF8, "text/plain")
        };
        badCt.Headers.Add("X-Haspra-Csrf", nonce);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await client.SendAsync(badCt)).StatusCode);

        // Non-JSON chunked Transfer-Encoding (no Content-Length) -> 415
        using var chunkedBadCt = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:5101/admin/api/controls/pause")
        {
            Content = new StreamContent(new MemoryStream(Encoding.UTF8.GetBytes("""{"paused":true}""")))
        };
        chunkedBadCt.Content.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        chunkedBadCt.Headers.TransferEncodingChunked = true;
        chunkedBadCt.Headers.Add("X-Haspra-Csrf", nonce);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await client.SendAsync(chunkedBadCt)).StatusCode);

        using var withCsrf = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:5101/admin/api/controls/pause")
        {
            Content = new StringContent("""{"paused":false}""", Encoding.UTF8, "application/json")
        };
        withCsrf.Headers.Add("X-Haspra-Csrf", nonce);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(withCsrf)).StatusCode);
        Assert.False(_factory.Services.GetRequiredService<ISystemControlState>().IsPaused);
    }


    [Fact]
    public async Task McpPort_PayloadExceedingMaxRequestBodyBytes_Returns413PayloadTooLarge()
    {
        var client = _factory.CreateClient();
        var authSvc = _factory.Services.GetRequiredService<BearerTokenAuthService>();
        var pat = BearerTokenAuthService.GenerateToken("haspra_live_", 32);
        await authSvc.RotateStaticTokenForTestingAsync(pat, keepPreviousWithGrace: false);

        // Default MaxRequestBodyBytes is 2 MiB (2,097,152 bytes); send > 2 MiB payload
        var oversizedBody = new string('x', (2 * 1024 * 1024) + 1024);
        using var req = BuildMcpRequest(oversizedBody, bearerToken: pat);
        using var res = await client.SendAsync(req);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, res.StatusCode);
        var json = await res.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(HaspraErrorCodes.PayloadTooLarge, doc.RootElement.GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task McpPort_InvalidBearerToken_BroadcastsSseAuditEntryRealTime()
    {
        var client = _factory.CreateClient();
        _factory.Services.GetRequiredService<AuthFailureRateLimiter>().Reset();

        using var sseCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var sseReq = new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1:5101/admin/api/stream");
        using var sseRes = await client.SendAsync(sseReq, HttpCompletionOption.ResponseHeadersRead, sseCts.Token);
        Assert.Equal(HttpStatusCode.OK, sseRes.StatusCode);
        using var sseReader = new StreamReader(await sseRes.Content.ReadAsStreamAsync(sseCts.Token));

        using var badReq = BuildMcpRequest("""{"jsonrpc":"2.0","id":1,"method":"ping"}""", bearerToken: "haspra_live_bad_sse_probe");
        badReq.Headers.Add("CF-Connecting-IP", "198.51.100.77");
        using var badRes = await client.SendAsync(badReq);
        Assert.Equal(HttpStatusCode.Unauthorized, badRes.StatusCode);

        var sawEvent = false;
        while (!sseCts.IsCancellationRequested)
        {
            var line = await sseReader.ReadLineAsync(sseCts.Token);
            if (line is null) break;
            if (line.Contains("AUTH_INVALID", StringComparison.Ordinal) && line.Contains("http_auth", StringComparison.Ordinal))
            {
                sawEvent = true;
                break;
            }
        }

        Assert.True(sawEvent, "Expected real-time SSE audit_entry broadcast on /mcp AUTH_INVALID.");
    }

    [Fact]
    public async Task McpPort_EmptyHostHeader_RejectedWith400WhenAllowedHostsConfigured()
    {
        var nextCalled = false;
        var middleware = new DualPortSecurityMiddleware(
            _ => { nextCalled = true; return Task.CompletedTask; },
            Options.Create(new HaspraOptions { McpPort = 5100, AdminPort = 5101, AllowedHosts = ["127.0.0.1", "localhost"] }),
            new AdminNonceProvider());

        var ctx = new DefaultHttpContext();
        ctx.Connection.LocalPort = 5100;
        ctx.Request.Method = HttpMethods.Get;
        ctx.Request.Path = "/healthz";
        ctx.Request.Host = new HostString(); // HTTP/1.0 missing Host header
        ctx.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(ctx);

        Assert.False(nextCalled);
        Assert.Equal(StatusCodes.Status400BadRequest, ctx.Response.StatusCode);
    }

    private static HttpRequestMessage BuildMcpRequest(string jsonBody, string? bearerToken = null, string? origin = null)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:5100/mcp")
        {
            Content = new StringContent(jsonBody, Encoding.UTF8, "application/json")
        };
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        if (!string.IsNullOrWhiteSpace(bearerToken))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
        if (!string.IsNullOrWhiteSpace(origin))
            req.Headers.Add("Origin", origin);
        return req;
    }

    private static async Task<(bool IsError, string Text)> CallMcpToolAsync(
        HttpClient client, string bearerToken, string toolName, object arguments)
    {
        var rpcPayload = JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            id = Guid.NewGuid().ToString("N")[..8],
            method = "tools/call",
            @params = new { name = toolName, arguments }
        });

        using var req = BuildMcpRequest(rpcPayload, bearerToken: bearerToken);
        using var res = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        using var doc = await ParseMcpJsonRpcAsync(res);
        var result = doc.RootElement.GetProperty("result");
        var isError = result.TryGetProperty("isError", out var errEl) && errEl.ValueKind == JsonValueKind.True;
        var text = result.GetProperty("content")[0].GetProperty("text").GetString() ?? string.Empty;
        return (isError, text);
    }

    private static async Task<JsonDocument> ParseMcpJsonRpcAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        var mediaType = response.Content.Headers.ContentType?.MediaType;
        if (string.Equals(mediaType, "text/event-stream", StringComparison.OrdinalIgnoreCase) ||
            body.Contains("\ndata:", StringComparison.Ordinal) ||
            body.StartsWith("data:", StringComparison.Ordinal))
        {
            foreach (var rawLine in body.Split('\n'))
            {
                var line = rawLine.TrimEnd('\r');
                if (line.StartsWith("data:", StringComparison.Ordinal))
                {
                    var json = line["data:".Length..].Trim();
                    if (!string.IsNullOrEmpty(json))
                    {
                        return JsonDocument.Parse(json);
                    }
                }
            }
        }

        return JsonDocument.Parse(body);
    }

    private static void RunGit(string cwd, params string[] args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "git",
            WorkingDirectory = cwd,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var proc = Process.Start(psi)!;
        proc.WaitForExit(10000);
        Assert.Equal(0, proc.ExitCode);
    }

    public void Dispose()
    {
        _factory.Dispose();
        Environment.SetEnvironmentVariable("HASPRA_DATA_DIR", null);
        try { if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, recursive: true); } catch { }
    }
}
