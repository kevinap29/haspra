using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Haspra.Core;
using Haspra.Core.Common;
using Haspra.Core.Data;
using Haspra.Core.Features.Security;
using Haspra.Core.Mediator;
using Haspra.Host.Authentication;
using Haspra.Host.Cli;
using Haspra.Host.Services;
using Haspra.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Haspra.Tests;

[Collection("HostEnvTests")]
public sealed class OAuth21AndTokenRotationTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _dataDir;
    private readonly string _workspaceDir;
    private readonly WebApplicationFactory<Program> _factory;

    public OAuth21AndTokenRotationTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "haspra-2c-oauth-" + Guid.NewGuid().ToString("N")[..10]);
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
                    AutoApproveOverride = "FollowGlobal"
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
    public async Task OAuth21_FullOption1Flow_PkceS256_SingleUseCode_RotatingRefresh_ReplayRevocation_AndRfc7009Revoke()
    {
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var authSvc = _factory.Services.GetRequiredService<BearerTokenAuthService>();
        var gate = _factory.Services.GetRequiredService<IApprovalGateService>();
        var controlState = _factory.Services.GetRequiredService<ISystemControlState>();
        var oauthSvc = _factory.Services.GetRequiredService<OAuth21Service>();
        oauthSvc.ResetRateLimiterForTesting();

        // Rotate OAuth client secret so we know the plaintext client_id + client_secret
        var rotatedSecret = await authSvc.RotateOAuthClientSecretAsync("revoke_now");
        var clientId = rotatedSecret.ClientId;
        var clientSecret = rotatedSecret.PlaintextClientSecret;

        // Even with Auto-Approve: Full, oauth_authorize MUST ALWAYS stay manual!
        controlState.SetAutoApproveMode("full");

        var (verifier1, challenge1) = CreatePkcePair();
        const string redirectUri = "https://gemini.google.com/oauth/callback";
        const string stateVal = "st_xyz_123";

        // 1. GET /oauth/authorize with X-Forwarded-Proto: https -> 200 HTML waiting page + HttpOnly; SameSite=Lax; Secure cookie
        var authorizeUrl =
            $"http://127.0.0.1:5100/oauth/authorize?response_type=code&client_id={Uri.EscapeDataString(clientId)}" +
            $"&redirect_uri={Uri.EscapeDataString(redirectUri)}&scope=mcp%3Atools&state={stateVal}" +
            $"&code_challenge={Uri.EscapeDataString(challenge1)}&code_challenge_method=S256";

        using var authReq = new HttpRequestMessage(HttpMethod.Get, authorizeUrl);
        authReq.Headers.Add("X-Forwarded-Proto", "https");
        authReq.Headers.Add("CF-Connecting-IP", "198.51.100.21");
        using var authRes = await client.SendAsync(authReq);

        Assert.Equal(HttpStatusCode.OK, authRes.StatusCode);
        var html = await authRes.Content.ReadAsStringAsync();
        Assert.Contains("Waiting for local approval on", html);

        var setCookie = Assert.Single(authRes.Headers.GetValues("Set-Cookie"));
        Assert.Contains("haspra_oauth_poll=", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", setCookie, StringComparison.OrdinalIgnoreCase);

        var cookieValue = ExtractCookieValue(setCookie, OAuth21Service.PollCookieName);
        var reqIdMatch = Regex.Match(html, @"/oauth/authorize/(oar_[a-f0-9]+)/status");
        Assert.True(reqIdMatch.Success, "Waiting page must embed status poll URL.");
        var reqId = reqIdMatch.Groups[1].Value;

        // 2. Status endpoint without cookie -> 403; with cookie -> 200 pending
        using var noCookieRes = await client.GetAsync($"http://127.0.0.1:5100/oauth/authorize/{reqId}/status");
        Assert.Equal(HttpStatusCode.Forbidden, noCookieRes.StatusCode);

        using (var pollReq = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:5100/oauth/authorize/{reqId}/status"))
        {
            pollReq.Headers.Add("Cookie", $"{OAuth21Service.PollCookieName}={cookieValue}");
            using var pollRes = await client.SendAsync(pollReq);
            Assert.Equal(HttpStatusCode.OK, pollRes.StatusCode);
            using var doc = JsonDocument.Parse(await pollRes.Content.ReadAsStringAsync());
            Assert.Equal("pending", doc.RootElement.GetProperty("status").GetString());
        }

        // 3. Verify pending card in ApprovalGateService (manual-only, empty SessionScopeOptions)
        var card = gate.GetPendingApprovals().Single(p => p.Tool == "oauth_authorize" && p.RequestId == reqId);
        Assert.Equal("oauth", card.Workspace);
        Assert.Empty(card.SessionScopeOptions);
        Assert.NotNull(card.OAuthPayload);
        Assert.Equal("gemini.google.com", card.OAuthPayload!.RedirectHost);

        // Attempting Approve for Session on oauth_authorize must be rejected
        var badSession = await gate.ResolveAsync(card.Id, "session", "workspace:*");
        Assert.True(badSession.IsFailure);
        Assert.Equal(HaspraErrorCodes.ValidationFailed, badSession.Error!.ErrorCode);

        // Owner approves connection locally
        var approveRes = await gate.ResolveAsync(card.Id, "once");
        Assert.True(approveRes.IsSuccess);

        // 4. Poll status -> approved with redirectUrl containing ?code=haspra_code_...&state=...
        string? authCode = null;
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (DateTime.UtcNow < deadline)
        {
            using var pollReq = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:5100/oauth/authorize/{reqId}/status");
            pollReq.Headers.Add("Cookie", $"{OAuth21Service.PollCookieName}={cookieValue}");
            using var pollRes = await client.SendAsync(pollReq);
            using var doc = JsonDocument.Parse(await pollRes.Content.ReadAsStringAsync());
            if (doc.RootElement.GetProperty("status").GetString() == "approved")
            {
                var redir = doc.RootElement.GetProperty("redirectUrl").GetString()!;
                Assert.StartsWith(redirectUri, redir, StringComparison.Ordinal);
                Assert.Contains($"state={stateVal}", redir, StringComparison.Ordinal);
                var codeMatch = Regex.Match(redir, @"[?&]code=([^&]+)");
                Assert.True(codeMatch.Success);
                authCode = Uri.UnescapeDataString(codeMatch.Groups[1].Value);
                break;
            }
            await Task.Delay(25);
        }
        Assert.False(string.IsNullOrWhiteSpace(authCode));

        // 5. POST /oauth/token with client_secret_post + PKCE S256 verifier -> 200 OK (access_token 24h + refresh_token 30d)
        using var tokenRes = await PostFormAsync(client, "http://127.0.0.1:5100/oauth/token", new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = clientId,
            ["client_secret"] = clientSecret,
            ["code"] = authCode!,
            ["redirect_uri"] = redirectUri,
            ["code_verifier"] = verifier1
        });
        Assert.Equal(HttpStatusCode.OK, tokenRes.StatusCode);
        using var tokenDoc = JsonDocument.Parse(await tokenRes.Content.ReadAsStringAsync());
        var accessToken1 = tokenDoc.RootElement.GetProperty("access_token").GetString()!;
        var refreshToken1 = tokenDoc.RootElement.GetProperty("refresh_token").GetString()!;
        var expiresIn = tokenDoc.RootElement.GetProperty("expires_in").GetInt32();
        Assert.StartsWith("haspra_at_", accessToken1);
        Assert.StartsWith("haspra_rt_", refreshToken1);
        Assert.Equal(86400, expiresIn);

        // 6. Single-use authorization_code: second attempt with same code MUST fail with 400 invalid_grant
        using var reuseCodeRes = await PostFormAsync(client, "http://127.0.0.1:5100/oauth/token", new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = clientId,
            ["client_secret"] = clientSecret,
            ["code"] = authCode!,
            ["redirect_uri"] = redirectUri,
            ["code_verifier"] = verifier1
        });
        Assert.Equal(HttpStatusCode.BadRequest, reuseCodeRes.StatusCode);
        Assert.Contains("invalid_grant", await reuseCodeRes.Content.ReadAsStringAsync());

        // 7. Issued access_token1 works on POST /mcp
        Assert.Equal(HttpStatusCode.OK, await CallMcpToolsListStatusAsync(client, accessToken1));

        // 8. Rotating Refresh Token via HTTP Basic auth (client_secret_basic)
        using var refreshRes = await PostFormAsync(
            client,
            "http://127.0.0.1:5100/oauth/token",
            new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = refreshToken1
            },
            basicClientId: clientId,
            basicClientSecret: clientSecret);

        Assert.Equal(HttpStatusCode.OK, refreshRes.StatusCode);
        using var refreshDoc = JsonDocument.Parse(await refreshRes.Content.ReadAsStringAsync());
        var accessToken2 = refreshDoc.RootElement.GetProperty("access_token").GetString()!;
        var refreshToken2 = refreshDoc.RootElement.GetProperty("refresh_token").GetString()!;
        Assert.NotEqual(accessToken1, accessToken2);
        Assert.NotEqual(refreshToken1, refreshToken2);

        // Old access_token1 is invalidated; new access_token2 succeeds on POST /mcp
        Assert.Equal(HttpStatusCode.Unauthorized, await CallMcpToolsListStatusAsync(client, accessToken1));
        Assert.Equal(HttpStatusCode.OK, await CallMcpToolsListStatusAsync(client, accessToken2));

        // 9. Replay Detection: replaying old refreshToken1 MUST fail AND revoke the ENTIRE session (including accessToken2 & refreshToken2)!
        using var replayRes = await PostFormAsync(
            client,
            "http://127.0.0.1:5100/oauth/token",
            new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = refreshToken1
            },
            basicClientId: clientId,
            basicClientSecret: clientSecret);

        Assert.Equal(HttpStatusCode.BadRequest, replayRes.StatusCode);
        Assert.Contains("invalid_grant", await replayRes.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, await CallMcpToolsListStatusAsync(client, accessToken2));

        using var postReplayRefresh = await PostFormAsync(
            client,
            "http://127.0.0.1:5100/oauth/token",
            new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = refreshToken2
            },
            basicClientId: clientId,
            basicClientSecret: clientSecret);
        Assert.Equal(HttpStatusCode.BadRequest, postReplayRefresh.StatusCode);

        // 10. RFC 7009 POST /oauth/revoke revokes an active session immediately and returns 200 OK
        var freshSession = await authSvc.IssueOAuthSessionAsync("gemini.google.com");
        Assert.Equal(HttpStatusCode.OK, await CallMcpToolsListStatusAsync(client, freshSession.AccessToken));

        using var revokeRes = await PostFormAsync(
            client,
            "http://127.0.0.1:5100/oauth/revoke",
            new Dictionary<string, string> { ["token"] = freshSession.RefreshToken },
            basicClientId: clientId,
            basicClientSecret: clientSecret);
        Assert.Equal(HttpStatusCode.OK, revokeRes.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, await CallMcpToolsListStatusAsync(client, freshSession.AccessToken));
    }

    [Fact]
    public async Task OAuth21_AuthorizeGuardrails_PkceMandatory_RedirectAllowlist_RateLimit5_AndMaxPending3()
    {
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var authSvc = _factory.Services.GetRequiredService<BearerTokenAuthService>();
        var gate = _factory.Services.GetRequiredService<IApprovalGateService>();
        var oauthSvc = _factory.Services.GetRequiredService<OAuth21Service>();
        oauthSvc.ResetRateLimiterForTesting();

        var status = await authSvc.GetStatusAsync();
        var clientId = status.OAuth.ClientId;
        var (_, challenge) = CreatePkcePair();

        // 1. Open redirect blocked (evil domain, http on google, userinfo, fragment)
        Assert.False(OAuth21Service.IsAllowedRedirectUri("https://evil.example/cb", new HaspraOptions().OAuth.AllowedRedirectUriPatterns, out _));
        Assert.False(OAuth21Service.IsAllowedRedirectUri("https://google.com.evil.example/cb", new HaspraOptions().OAuth.AllowedRedirectUriPatterns, out _));
        Assert.False(OAuth21Service.IsAllowedRedirectUri("http://gemini.google.com/cb", new HaspraOptions().OAuth.AllowedRedirectUriPatterns, out _));
        Assert.False(OAuth21Service.IsAllowedRedirectUri("https://user:pass@gemini.google.com/cb", new HaspraOptions().OAuth.AllowedRedirectUriPatterns, out _));
        Assert.False(OAuth21Service.IsAllowedRedirectUri("https://gemini.google.com/cb#frag", new HaspraOptions().OAuth.AllowedRedirectUriPatterns, out _));
        Assert.True(OAuth21Service.IsAllowedRedirectUri("https://gemini.google.com/oauth/callback", new HaspraOptions().OAuth.AllowedRedirectUriPatterns, out _));
        Assert.True(OAuth21Service.IsAllowedRedirectUri("http://127.0.0.1:6274/oauth/callback", new HaspraOptions().OAuth.AllowedRedirectUriPatterns, out _));
        Assert.True(OAuth21Service.IsAllowedRedirectUri("http://localhost:3000/callback", new HaspraOptions().OAuth.AllowedRedirectUriPatterns, out _));

        // 2. Non-S256 PKCE rejected with 400
        using (var plainPkceReq = new HttpRequestMessage(
            HttpMethod.Get,
            $"http://127.0.0.1:5100/oauth/authorize?response_type=code&client_id={Uri.EscapeDataString(clientId)}" +
            $"&redirect_uri={Uri.EscapeDataString("https://gemini.google.com/cb")}&code_challenge={challenge}&code_challenge_method=plain"))
        {
            plainPkceReq.Headers.Add("CF-Connecting-IP", "198.51.100.31");
            using var res = await client.SendAsync(plainPkceReq);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }

        // 3. Separate MaxPendingOAuthApprovals = 3 cap (4th pending rejected with 429 APPROVAL_QUEUE_FULL)
        for (var i = 0; i < 3; i++)
        {
            using var req = new HttpRequestMessage(
                HttpMethod.Get,
                $"http://127.0.0.1:5100/oauth/authorize?response_type=code&client_id={Uri.EscapeDataString(clientId)}" +
                $"&redirect_uri={Uri.EscapeDataString("http://127.0.0.1:6274/cb")}&code_challenge={challenge}&code_challenge_method=S256");
            req.Headers.Add("CF-Connecting-IP", $"198.51.100.{40 + i}");
            using var res = await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        }

        Assert.Equal(3, gate.GetPendingApprovals().Count(p => p.Tool == "oauth_authorize"));

        using (var fourthReq = new HttpRequestMessage(
            HttpMethod.Get,
            $"http://127.0.0.1:5100/oauth/authorize?response_type=code&client_id={Uri.EscapeDataString(clientId)}" +
            $"&redirect_uri={Uri.EscapeDataString("http://127.0.0.1:6274/cb")}&code_challenge={challenge}&code_challenge_method=S256"))
        {
            fourthReq.Headers.Add("CF-Connecting-IP", "198.51.100.49");
            using var fourthRes = await client.SendAsync(fourthReq);
            Assert.Equal(HttpStatusCode.TooManyRequests, fourthRes.StatusCode);
            Assert.Contains(HaspraErrorCodes.ApprovalQueueFull, await fourthRes.Content.ReadAsStringAsync());
        }

        await gate.RejectAllPendingAsync("test cleanup");

        // 4. Rate limit 5 requests / 60s / IP -> 6th returns 429 + Retry-After: 60
        for (var i = 0; i < 5; i++)
        {
            using var rlReq = new HttpRequestMessage(
                HttpMethod.Get,
                $"http://127.0.0.1:5100/oauth/authorize?response_type=code&client_id=wrong_client");
            rlReq.Headers.Add("CF-Connecting-IP", "198.51.100.99");
            using var rlRes = await client.SendAsync(rlReq);
            Assert.Equal(HttpStatusCode.BadRequest, rlRes.StatusCode);
        }

        using (var sixthReq = new HttpRequestMessage(
            HttpMethod.Get,
            $"http://127.0.0.1:5100/oauth/authorize?response_type=code&client_id=wrong_client"))
        {
            sixthReq.Headers.Add("CF-Connecting-IP", "198.51.100.99");
            using var sixthRes = await client.SendAsync(sixthReq);
            Assert.Equal(HttpStatusCode.TooManyRequests, sixthRes.StatusCode);
            Assert.Equal("60", sixthRes.Headers.GetValues("Retry-After").First());
        }
    }

    [Fact]
    public async Task SecurityTokenSlices_RotateOAuthSecret_GraceAndRevokeNow_RevokeSessions_AndStaticTokenRotation()
    {
        using var scope = _factory.Services.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
        var authSvc = _factory.Services.GetRequiredService<IBearerTokenAuthService>();

        // 1. RotateOAuthSecret (revoke_now -> get secret1, then grace_10m -> both secret1 and secret2 accepted)
        var rot1 = await mediator.SendAsync(new RotateOAuthSecretCommand("revoke_now"));
        Assert.True(rot1.IsSuccess);
        var clientId = rot1.Value!.ClientId;
        var secret1 = rot1.Value.PlaintextClientSecret;
        Assert.StartsWith("haspra_secret_", secret1);
        Assert.Null(rot1.Value.TokenStatus.OAuth.PreviousClientSecretFingerprint);

        var rot2 = await mediator.SendAsync(new RotateOAuthSecretCommand("grace_10m"));
        Assert.True(rot2.IsSuccess);
        var secret2 = rot2.Value!.PlaintextClientSecret;
        Assert.NotEqual(secret1, secret2);
        Assert.NotNull(rot2.Value.TokenStatus.OAuth.PreviousClientSecretFingerprint);

        Assert.True((await authSvc.ValidateOAuthClientAsync(clientId, secret1, requireSecret: true)).IsValid);
        Assert.True((await authSvc.ValidateOAuthClientAsync(clientId, secret2, requireSecret: true)).IsValid);

        // RevokePreviousOAuthSecret immediately kills secret1 while secret2 stays valid
        var revPrev = await mediator.SendAsync(new RevokePreviousOAuthSecretCommand());
        Assert.True(revPrev.IsSuccess);
        Assert.Null(revPrev.Value!.OAuth.PreviousClientSecretFingerprint);
        Assert.False((await authSvc.ValidateOAuthClientAsync(clientId, secret1, requireSecret: true)).IsValid);
        Assert.True((await authSvc.ValidateOAuthClientAsync(clientId, secret2, requireSecret: true)).IsValid);

        // 2. RevokeOAuthSessions clears all active OAuth sessions
        var sess = await authSvc.IssueOAuthSessionAsync("gemini.google.com");
        Assert.True((await authSvc.ValidateBearerTokenAsync(sess.AccessToken)).IsAuthenticated);

        var revSess = await mediator.SendAsync(new RevokeOAuthSessionsCommand());
        Assert.True(revSess.IsSuccess);
        Assert.True(revSess.Value!.RevokedCount >= 1);
        Assert.Equal(0, revSess.Value.TokenStatus.OAuth.ActiveSessionsCount);
        Assert.False((await authSvc.ValidateBearerTokenAsync(sess.AccessToken)).IsAuthenticated);

        // 3. Static PAT RotateToken (grace_10m) + RevokePreviousToken
        var pat1 = (await mediator.SendAsync(new RotateTokenCommand("revoke_now"))).Value!.PlaintextToken;
        var pat2Res = await mediator.SendAsync(new RotateTokenCommand("grace_10m"));
        Assert.True(pat2Res.IsSuccess);
        var pat2 = pat2Res.Value!.PlaintextToken;
        Assert.True((await authSvc.ValidateBearerTokenAsync(pat1)).IsAuthenticated);
        Assert.True((await authSvc.ValidateBearerTokenAsync(pat2)).IsAuthenticated);

        var revPrevPat = await mediator.SendAsync(new RevokePreviousTokenCommand());
        Assert.True(revPrevPat.IsSuccess);
        Assert.False((await authSvc.ValidateBearerTokenAsync(pat1)).IsAuthenticated);
        Assert.True((await authSvc.ValidateBearerTokenAsync(pat2)).IsAuthenticated);
    }

    [Fact]
    public async Task CliTokenRotate_WritesSecretsDatAtomically_AndRunningDaemonHotReloads()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "haspra-cli-rotate-" + Guid.NewGuid().ToString("N")[..10]);
        var dataDir = Path.Combine(tempRoot, "data");
        Directory.CreateDirectory(dataDir);

        try
        {
            var paths = new HaspraPathProvider(dataDir);
            var protector = OperatingSystem.IsWindows()
                ? (ISecretProtector)new WindowsDpapiSecretProtector()
                : new UnixFileModeSecretProtector();
            var opts = Options.Create(new HaspraOptions());
            var pathGuard = new WorkspacePathGuard(paths);

            // Simulate running daemon auth service + FileSystemWatcher
            var daemonAuth = new BearerTokenAuthService(paths, protector, opts, NullLogger<BearerTokenAuthService>.Instance);
            var boot = await daemonAuth.EnsureInitializedAsync();
            var initialPat = boot.PlaintextStaticPat!;

            var events = new ConcurrentQueue<TokenStatusDto>();
            var broadcaster = new InlineTokenBroadcaster((name, payload) =>
            {
                if (name == "token_status_changed" && payload is TokenStatusDto dto)
                {
                    events.Enqueue(dto);
                }
            });

            using var watcher = new SecretsFileWatcherHostedService(
                paths,
                daemonAuth,
                broadcaster,
                NullLogger<SecretsFileWatcherHostedService>.Instance);
            await watcher.StartAsync(CancellationToken.None);

            // External CLI process rotates token with --mode grace_10m
            var cliAuth = new BearerTokenAuthService(paths, protector, opts, NullLogger<BearerTokenAuthService>.Instance);
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();

            var exitCode = await CliCommandHandler.TryHandleAsync(
                ["token", "rotate", "--mode", "grace_10m"],
                paths,
                cliAuth,
                pathGuard,
                opts,
                CancellationToken.None,
                stdout,
                stderr);

            Assert.Equal(0, exitCode);
            var cliOut = stdout.ToString();
            var patMatch = Regex.Match(cliOut, @"Static Bearer PAT\s*:\s*(haspra_live_[A-Za-z0-9_-]+)");
            Assert.True(patMatch.Success, cliOut);
            var rotatedPat = patMatch.Groups[1].Value;
            Assert.NotEqual(initialPat, rotatedPat);

            // Daemon hot-reloads and accepts BOTH new PAT and previous PAT (grace_10m)
            Assert.True((await daemonAuth.ValidateBearerTokenAsync(rotatedPat)).IsAuthenticated);
            Assert.True((await daemonAuth.ValidateBearerTokenAsync(initialPat)).IsAuthenticated);

            // External CLI process rotates with --mode revoke_now -> previous PAT immediately rejected by daemon
            using var stdout2 = new StringWriter();
            using var stderr2 = new StringWriter();
            var exitCode2 = await CliCommandHandler.TryHandleAsync(
                ["token", "rotate", "--mode=revoke_now"],
                paths,
                cliAuth,
                pathGuard,
                opts,
                CancellationToken.None,
                stdout2,
                stderr2);

            Assert.Equal(0, exitCode2);
            var patMatch2 = Regex.Match(stdout2.ToString(), @"Static Bearer PAT\s*:\s*(haspra_live_[A-Za-z0-9_-]+)");
            Assert.True(patMatch2.Success);
            var rotatedPat2 = patMatch2.Groups[1].Value;

            Assert.True((await daemonAuth.ValidateBearerTokenAsync(rotatedPat2)).IsAuthenticated);
            Assert.False((await daemonAuth.ValidateBearerTokenAsync(rotatedPat)).IsAuthenticated);

            // Invalid mode returns exit code 1
            using var badOut = new StringWriter();
            using var badErr = new StringWriter();
            var badExit = await CliCommandHandler.TryHandleAsync(
                ["token", "rotate", "--mode", "invalid"],
                paths,
                cliAuth,
                pathGuard,
                opts,
                CancellationToken.None,
                badOut,
                badErr);
            Assert.Equal(1, badExit);

            await watcher.StopAsync(CancellationToken.None);
        }
        finally
        {
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task SecretsFileWatcher_ConcurrentStopAsyncAndDispose_NeverThrows()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "haspra-watcher-race-" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(tempRoot);
        try
        {
            var paths = new HaspraPathProvider(tempRoot);
            var protector = OperatingSystem.IsWindows()
                ? (ISecretProtector)new WindowsDpapiSecretProtector()
                : new UnixFileModeSecretProtector();
            var opts = Options.Create(new HaspraOptions());
            var authService = new BearerTokenAuthService(paths, protector, opts, NullLogger<BearerTokenAuthService>.Instance);
            await authService.EnsureInitializedAsync();
            var broadcaster = new InlineTokenBroadcaster((_, _) => { });

            for (var i = 0; i < 25; i++)
            {
                var svc = new SecretsFileWatcherHostedService(
                    paths,
                    authService,
                    broadcaster,
                    NullLogger<SecretsFileWatcherHostedService>.Instance);

                await svc.StartAsync(CancellationToken.None);

                using var gate = new ManualResetEventSlim(false);
                var stopTask = Task.Run(async () =>
                {
                    gate.Wait();
                    await svc.StopAsync(CancellationToken.None);
                });
                var disposeTask = Task.Run(() =>
                {
                    gate.Wait();
                    svc.Dispose();
                });

                gate.Set();
                await Task.WhenAll(stopTask, disposeTask);

                // Calling StopAsync and Dispose again after concurrent teardown must remain idempotent
                await svc.StopAsync(CancellationToken.None);
                svc.Dispose();
            }
        }
        finally
        {
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task OAuth21_TokenAndRevokeEndpoints_RateLimitAuditAndSseOnInvalidClient()
    {
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var rateLimiter = _factory.Services.GetRequiredService<AuthFailureRateLimiter>();
        rateLimiter.Reset();

        var authSvc = _factory.Services.GetRequiredService<BearerTokenAuthService>();
        var status = await authSvc.GetStatusAsync();
        var clientId = status.OAuth.ClientId;

        // Open SSE stream on :5101 to verify real-time audit_entry broadcast
        using var sseCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var sseReq = new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1:5101/admin/api/stream");
        using var sseRes = await client.SendAsync(sseReq, HttpCompletionOption.ResponseHeadersRead, sseCts.Token);
        Assert.Equal(HttpStatusCode.OK, sseRes.StatusCode);
        using var sseReader = new StreamReader(await sseRes.Content.ReadAsStreamAsync(sseCts.Token));

        // 10x invalid client_secret on /oauth/token from same IP -> all 401; 11th -> 429 + Retry-After: 60
        const string attackerIp1 = "198.51.100.151";
        for (var i = 0; i < 10; i++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:5100/oauth/token")
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "authorization_code",
                    ["client_id"] = clientId,
                    ["client_secret"] = "haspra_secret_wrong_" + i
                })
            };
            req.Headers.Add("CF-Connecting-IP", attackerIp1);
            using var res = await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        }

        using (var eleventhReq = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:5100/oauth/token")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["client_id"] = clientId,
                ["client_secret"] = "haspra_secret_wrong_11"
            })
        })
        {
            eleventhReq.Headers.Add("CF-Connecting-IP", attackerIp1);
            using var eleventhRes = await client.SendAsync(eleventhReq);
            Assert.Equal(HttpStatusCode.TooManyRequests, eleventhRes.StatusCode);
            Assert.Equal("60", eleventhRes.Headers.GetValues("Retry-After").First());
        }

        // 10x invalid client_secret on /oauth/revoke from second IP -> 11th -> 429 + Retry-After: 60
        const string attackerIp2 = "198.51.100.152";
        for (var i = 0; i < 10; i++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:5100/oauth/revoke")
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["client_id"] = clientId,
                    ["client_secret"] = "haspra_secret_wrong_rev_" + i,
                    ["token"] = "haspra_rt_dummy"
                })
            };
            req.Headers.Add("CF-Connecting-IP", attackerIp2);
            using var res = await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        }

        using (var eleventhRevReq = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:5100/oauth/revoke")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = clientId,
                ["client_secret"] = "haspra_secret_wrong_rev_11",
                ["token"] = "haspra_rt_dummy"
            })
        })
        {
            eleventhRevReq.Headers.Add("CF-Connecting-IP", attackerIp2);
            using var eleventhRevRes = await client.SendAsync(eleventhRevReq);
            Assert.Equal(HttpStatusCode.TooManyRequests, eleventhRevRes.StatusCode);
            Assert.Equal("60", eleventhRevRes.Headers.GetValues("Retry-After").First());
        }

        // Verify SQLite audit_entries recorded AUTH_INVALID for both oauth_token and oauth_revoke
        var dbFactory = _factory.Services.GetRequiredService<IDbContextFactory<HaspraDbContext>>();
        await using var db = await dbFactory.CreateDbContextAsync();
        var entries = await db.AuditEntries.AsNoTracking().ToListAsync();
        Assert.Contains(entries, e => e.Tool == "oauth_token" && e.Decision == "BLOCKED" && e.ErrorCode == HaspraErrorCodes.AuthInvalid);
        Assert.Contains(entries, e => e.Tool == "oauth_revoke" && e.Decision == "BLOCKED" && e.ErrorCode == HaspraErrorCodes.AuthInvalid);

        // Verify SSE broadcast emitted real-time audit_entry containing AUTH_INVALID
        var sawAuditSse = false;
        while (!sseCts.IsCancellationRequested)
        {
            var line = await sseReader.ReadLineAsync(sseCts.Token);
            if (line is null) break;
            if (line.Contains("AUTH_INVALID", StringComparison.Ordinal) && line.Contains("oauth_token", StringComparison.Ordinal))
            {
                sawAuditSse = true;
                break;
            }
        }

        Assert.True(sawAuditSse, "Expected real-time SSE audit_entry event for oauth_token AUTH_INVALID.");
    }

    [Fact]
    public async Task OAuth21_AuthorizeRateLimiter_FailClosedWhenBucketCapReached()
    {
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var oauthSvc = _factory.Services.GetRequiredService<OAuth21Service>();
        oauthSvc.ResetRateLimiterForTesting();

        oauthSvc.FillRateLimitBucketsForTesting(10_000);
        Assert.Equal(10_000, oauthSvc.RateLimitBucketCountForTesting);

        using var req = new HttpRequestMessage(
            HttpMethod.Get,
            "http://127.0.0.1:5100/oauth/authorize?response_type=code&client_id=any_client");
        req.Headers.Add("CF-Connecting-IP", "203.0.113.222");
        using var res = await client.SendAsync(req);

        Assert.Equal(HttpStatusCode.TooManyRequests, res.StatusCode);
        Assert.Equal("60", res.Headers.GetValues("Retry-After").First());
        Assert.Equal(10_000, oauthSvc.RateLimitBucketCountForTesting);

        oauthSvc.ResetRateLimiterForTesting();
    }

    [Fact]
    public async Task OAuth21_Authorize_Returns503WhenHaspraIsPaused()
    {
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var controlState = _factory.Services.GetRequiredService<ISystemControlState>();
        var oauthSvc = _factory.Services.GetRequiredService<OAuth21Service>();
        oauthSvc.ResetRateLimiterForTesting();

        controlState.SetPaused(true);
        try
        {
            using var req = new HttpRequestMessage(
                HttpMethod.Get,
                "http://127.0.0.1:5100/oauth/authorize?response_type=code&client_id=any_client");
            req.Headers.Add("CF-Connecting-IP", "198.51.100.205");
            using var res = await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, res.StatusCode);
            Assert.Contains("Haspra is paused by user", await res.Content.ReadAsStringAsync());
        }
        finally
        {
            controlState.SetPaused(false);
        }
    }

    [Fact]
    public async Task OAuth21_RevokeAllSessions_InvalidatesPendingAuthorizationCodes()
    {
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var authSvc = _factory.Services.GetRequiredService<BearerTokenAuthService>();
        var gate = _factory.Services.GetRequiredService<IApprovalGateService>();
        var oauthSvc = _factory.Services.GetRequiredService<OAuth21Service>();
        oauthSvc.ResetRateLimiterForTesting();

        var rotated = await authSvc.RotateOAuthClientSecretAsync("revoke_now");
        var (verifier, challenge) = CreatePkcePair();
        const string redirectUri = "http://127.0.0.1:6274/oauth/cb";

        var authorizeUrl =
            $"http://127.0.0.1:5100/oauth/authorize?response_type=code&client_id={Uri.EscapeDataString(rotated.ClientId)}" +
            $"&redirect_uri={Uri.EscapeDataString(redirectUri)}&scope=mcp%3Atools&code_challenge={Uri.EscapeDataString(challenge)}&code_challenge_method=S256";

        using var authReq = new HttpRequestMessage(HttpMethod.Get, authorizeUrl);
        authReq.Headers.Add("CF-Connecting-IP", "198.51.100.211");
        using var authRes = await client.SendAsync(authReq);
        Assert.Equal(HttpStatusCode.OK, authRes.StatusCode);
        var html = await authRes.Content.ReadAsStringAsync();
        var cookieValue = ExtractCookieValue(Assert.Single(authRes.Headers.GetValues("Set-Cookie")), OAuth21Service.PollCookieName);
        var reqId = Regex.Match(html, @"/oauth/authorize/(oar_[a-f0-9]+)/status").Groups[1].Value;

        var card = gate.GetPendingApprovals().Single(p => p.Tool == "oauth_authorize" && p.RequestId == reqId);
        Assert.True((await gate.ResolveAsync(card.Id, "once")).IsSuccess);

        string? authCode = null;
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (DateTime.UtcNow < deadline)
        {
            using var pollReq = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:5100/oauth/authorize/{reqId}/status");
            pollReq.Headers.Add("Cookie", $"{OAuth21Service.PollCookieName}={cookieValue}");
            using var pollRes = await client.SendAsync(pollReq);
            using var doc = JsonDocument.Parse(await pollRes.Content.ReadAsStringAsync());
            if (doc.RootElement.GetProperty("status").GetString() == "approved")
            {
                var redir = doc.RootElement.GetProperty("redirectUrl").GetString()!;
                authCode = Uri.UnescapeDataString(Regex.Match(redir, @"[?&]code=([^&]+)").Groups[1].Value);
                break;
            }
            await Task.Delay(25);
        }
        Assert.False(string.IsNullOrWhiteSpace(authCode));

        // Revoke all OAuth sessions via Mediator -> must ALSO invalidate pending authorization_code!
        using (var scope = _factory.Services.CreateScope())
        {
            var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
            var revRes = await mediator.SendAsync(new RevokeOAuthSessionsCommand());
            Assert.True(revRes.IsSuccess);
        }

        using var tokenRes = await PostFormAsync(client, "http://127.0.0.1:5100/oauth/token", new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = rotated.ClientId,
            ["client_secret"] = rotated.PlaintextClientSecret,
            ["code"] = authCode!,
            ["redirect_uri"] = redirectUri,
            ["code_verifier"] = verifier
        });
        Assert.Equal(HttpStatusCode.BadRequest, tokenRes.StatusCode);
        Assert.Contains("invalid_grant", await tokenRes.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task BearerTokenAuthService_CliRotateThenDaemonMutation_DoesNotOverwriteCliPat()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "haspra-lost-update-" + Guid.NewGuid().ToString("N")[..10]);
        var dataDir = Path.Combine(tempRoot, "data");
        Directory.CreateDirectory(dataDir);

        try
        {
            var paths = new HaspraPathProvider(dataDir);
            var protector = OperatingSystem.IsWindows()
                ? (ISecretProtector)new WindowsDpapiSecretProtector()
                : new UnixFileModeSecretProtector();
            var opts = Options.Create(new HaspraOptions());
            var pathGuard = new WorkspacePathGuard(paths);

            var daemonAuth = new BearerTokenAuthService(paths, protector, opts, NullLogger<BearerTokenAuthService>.Instance);
            await daemonAuth.EnsureInitializedAsync();

            // Wait briefly so filesystem LastWriteTimeUtc advances cleanly on all platforms
            await Task.Delay(30);

            // External CLI rotates PAT directly on disk
            var cliAuth = new BearerTokenAuthService(paths, protector, opts, NullLogger<BearerTokenAuthService>.Instance);
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var exit = await CliCommandHandler.TryHandleAsync(
                ["token", "rotate", "--mode", "revoke_now"],
                paths, cliAuth, pathGuard, opts, CancellationToken.None, stdout, stderr);
            Assert.Equal(0, exit);

            var cliPat = Regex.Match(stdout.ToString(), @"Static Bearer PAT\s*:\s*(haspra_live_[A-Za-z0-9_-]+)").Groups[1].Value;
            Assert.StartsWith("haspra_live_", cliPat);

            // Before any FileSystemWatcher event fires, daemon mutates secrets.dat via OAuth operations
            var session = await daemonAuth.IssueOAuthSessionAsync("gemini.google.com");
            Assert.StartsWith("haspra_at_", session.AccessToken);
            _ = await daemonAuth.RotateOAuthClientSecretAsync("revoke_now");

            // CLI-rotated PAT MUST still be valid (not clobbered by stale daemon cache!)
            var patCheck = await daemonAuth.ValidateBearerTokenAsync(cliPat);
            Assert.True(patCheck.IsAuthenticated, "CLI-rotated PAT was overwritten by stale daemon secrets.dat cache!");
            Assert.True((await daemonAuth.ValidateBearerTokenAsync(session.AccessToken)).IsAuthenticated);
        }
        finally
        {
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public void IsSecureRequest_IgnoresSpoofedForwardedProto_FromNonLoopbackPeer()
    {
        var directHttps = new DefaultHttpContext();
        directHttps.Request.Scheme = "https";
        Assert.True(HaspraMcpBearerAuthenticationHandler.IsSecureRequest(directHttps));

        var loopbackForwarded = new DefaultHttpContext();
        loopbackForwarded.Request.Scheme = "http";
        loopbackForwarded.Connection.RemoteIpAddress = IPAddress.Loopback;
        loopbackForwarded.Items[HaspraMcpBearerAuthenticationHandler.DirectPeerIsLoopbackItemKey] = true;
        loopbackForwarded.Request.Headers["X-Forwarded-Proto"] = "https";
        Assert.True(HaspraMcpBearerAuthenticationHandler.IsSecureRequest(loopbackForwarded));

        var spoofedExternal = new DefaultHttpContext();
        spoofedExternal.Request.Scheme = "http";
        spoofedExternal.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.5");
        spoofedExternal.Items[HaspraMcpBearerAuthenticationHandler.DirectPeerIsLoopbackItemKey] = false;
        spoofedExternal.Request.Headers["X-Forwarded-Proto"] = "https";
        Assert.False(HaspraMcpBearerAuthenticationHandler.IsSecureRequest(spoofedExternal));
    }

    [Fact]
    public void IsAllowedRedirectUri_HandlesPathologicalWildcardPattern_FailClosedWithoutHang()
    {
        var patterns = new[] { "https://gemini.google.com/*a*a*a*a*a*a*a*a*a*b" };
        var longPath = "https://gemini.google.com/" + new string('a', 60) + "c";

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var allowed = OAuth21Service.IsAllowedRedirectUri(longPath, patterns, out _);
        sw.Stop();

        Assert.False(allowed);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"Redirect URI pattern check took too long: {sw.Elapsed}");
        Assert.True(OAuth21Service.IsAllowedRedirectUri(
            "https://gemini.google.com/oauth/callback",
            ["https://gemini.google.com/**"],
            out _));
    }

    [Fact]
    public async Task SecretsFileWatcherHostedService_ReloadFailure_RedactsSecretsFromWarningLog()
    {
        const string leakedToken = "haspra_live_watcher_reload_secret_888";
        var tempRoot = Path.Combine(Path.GetTempPath(), "haspra-watcher-redact-" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(tempRoot);
        try
        {
            var paths = new HaspraPathProvider(tempRoot);
            var protector = OperatingSystem.IsWindows()
                ? (ISecretProtector)new WindowsDpapiSecretProtector()
                : new UnixFileModeSecretProtector();
            var opts = Options.Create(new HaspraOptions());
            var realAuth = new BearerTokenAuthService(paths, protector, opts, NullLogger<BearerTokenAuthService>.Instance);

            var wrappedFailure = new InvalidOperationException(
                "Outer secrets reload failure",
                new IOException($"Failed to parse secrets.dat near token {leakedToken}"));
            var failingAuth = new ThrowingReloadAuthService(realAuth, wrappedFailure);

            var loggedMessages = new ConcurrentBag<string>();
            var logger = new CapturingWatcherLogger(loggedMessages);
            var broadcaster = new InlineTokenBroadcaster((_, _) => { });

            using var watcher = new SecretsFileWatcherHostedService(paths, failingAuth, broadcaster, logger);
            await watcher.TriggerReloadAndBroadcastAsync();

            var allLogs = string.Join("\n", loggedMessages);
            Assert.Contains("Failed to parse secrets.dat near token", allLogs, StringComparison.Ordinal);
            Assert.Contains("[REDACTED]", allLogs, StringComparison.Ordinal);
            Assert.DoesNotContain(leakedToken, allLogs, StringComparison.Ordinal);
            Assert.DoesNotContain("| EX=", allLogs, StringComparison.Ordinal);
        }
        finally
        {
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    private static (string Verifier, string Challenge) CreatePkcePair()
    {
        var verifier = BearerTokenAuthService.GenerateToken("pkce_", 32);
        var hash = SHA256.HashData(Encoding.ASCII.GetBytes(verifier));
        var challenge = Convert.ToBase64String(hash).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return (verifier, challenge);
    }

    private static string ExtractCookieValue(string setCookieHeader, string name)
    {
        var prefix = name + "=";
        var idx = setCookieHeader.IndexOf(prefix, StringComparison.Ordinal);
        Assert.True(idx >= 0, $"Cookie '{name}' not found in '{setCookieHeader}'.");
        var start = idx + prefix.Length;
        var end = setCookieHeader.IndexOf(';', start);
        return end < 0 ? setCookieHeader[start..] : setCookieHeader[start..end];
    }

    private static Task<HttpResponseMessage> PostFormAsync(
        HttpClient client,
        string url,
        Dictionary<string, string> form,
        string? basicClientId = null,
        string? basicClientSecret = null)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new FormUrlEncodedContent(form)
        };
        if (!string.IsNullOrWhiteSpace(basicClientId) && basicClientSecret is not null)
        {
            var raw = $"{Uri.EscapeDataString(basicClientId)}:{Uri.EscapeDataString(basicClientSecret)}";
            var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(raw));
            req.Headers.Authorization = new AuthenticationHeaderValue("Basic", b64);
        }

        return client.SendAsync(req);
    }

    private static async Task<HttpStatusCode> CallMcpToolsListStatusAsync(HttpClient client, string bearerToken)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:5100/mcp")
        {
            Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", Encoding.UTF8, "application/json")
        };
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
        req.Headers.Add("CF-Connecting-IP", "198.51.100." + Random.Shared.Next(100, 250));
        using var res = await client.SendAsync(req);
        return res.StatusCode;
    }

    public void Dispose()
    {
        _factory.Dispose();
        Environment.SetEnvironmentVariable("HASPRA_DATA_DIR", null);
        try { if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, recursive: true); } catch { }
    }

    private sealed class InlineTokenBroadcaster(Action<string, object> onEvent) : IHaspraEventBroadcaster
    {
        public Task PublishAsync(string eventName, object payload, CancellationToken ct = default)
        {
            onEvent(eventName, payload);
            return Task.CompletedTask;
        }
    }

    private sealed class CapturingWatcherLogger(ConcurrentBag<string> messages) : ILogger<SecretsFileWatcherHostedService>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            var rendered = formatter(state, exception);
            if (exception is not null)
            {
                rendered += " | EX=" + exception;
            }

            messages.Add(rendered);
        }
    }

    private sealed class ThrowingReloadAuthService(IBearerTokenAuthService inner, Exception reloadFailure) : IBearerTokenAuthService
    {
        public Task<SecretBootstrapResult> EnsureInitializedAsync(CancellationToken ct = default) => inner.EnsureInitializedAsync(ct);
        public Task<TokenAuthResult> ValidateBearerTokenAsync(string rawToken, CancellationToken ct = default) => inner.ValidateBearerTokenAsync(rawToken, ct);
        public Task<TokenStatusDto> GetStatusAsync(CancellationToken ct = default) => inner.GetStatusAsync(ct);
        public Task ReloadIfChangedAsync(CancellationToken ct = default) => inner.ReloadIfChangedAsync(ct);
        public Task<bool> ReloadIfChangedAndCheckUpdatedAsync(CancellationToken ct = default) => Task.FromException<bool>(reloadFailure);
        public Task<StaticTokenRotationResult> RotateStaticTokenAsync(string mode, CancellationToken ct = default) => inner.RotateStaticTokenAsync(mode, ct);
        public Task<TokenStatusDto> RevokePreviousStaticTokenAsync(CancellationToken ct = default) => inner.RevokePreviousStaticTokenAsync(ct);
        public Task<OAuthClientSecretRotationResult> RotateOAuthClientSecretAsync(string mode, CancellationToken ct = default) => inner.RotateOAuthClientSecretAsync(mode, ct);
        public Task<TokenStatusDto> RevokePreviousOAuthClientSecretAsync(CancellationToken ct = default) => inner.RevokePreviousOAuthClientSecretAsync(ct);
        public Task<OAuthSessionsRevocationResult> RevokeAllOAuthSessionsAsync(CancellationToken ct = default) => inner.RevokeAllOAuthSessionsAsync(ct);
        public Task<OAuthClientValidationResult> ValidateOAuthClientAsync(string clientId, string? clientSecret, bool requireSecret, CancellationToken ct = default) => inner.ValidateOAuthClientAsync(clientId, clientSecret, requireSecret, ct);
        public Task<OAuthSessionIssuanceResult> IssueOAuthSessionAsync(string redirectHost, CancellationToken ct = default) => inner.IssueOAuthSessionAsync(redirectHost, ct);
        public Task<OAuthRefreshResult> RefreshOAuthSessionAsync(string rawRefreshToken, CancellationToken ct = default) => inner.RefreshOAuthSessionAsync(rawRefreshToken, ct);
        public Task<bool> RevokeOAuthTokenAsync(string rawToken, CancellationToken ct = default) => inner.RevokeOAuthTokenAsync(rawToken, ct);
    }
}
