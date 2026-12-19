using System.Collections.Concurrent;
using System.ComponentModel;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Haspra.Core.Common;
using Haspra.Core.Data;
using Haspra.Core.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Haspra.Security;

public sealed partial class OAuth21Service(
    IBearerTokenAuthService authService,
    IApprovalGateService approvalGateService,
    ISystemControlState controlState,
    IDbContextFactory<HaspraDbContext> dbContextFactory,
    IHaspraEventBroadcaster broadcaster,
    IOutputRedactor outputRedactor,
    IOptions<HaspraOptions> options,
    ILogger<OAuth21Service> logger) : IOAuth21Service
{
    public const string PollCookieName = "haspra_oauth_poll";
    private const int AuthorizeRateLimitMaxPerMinute = 5;
    private const int MaxRateLimitBuckets = 10_000;
    private const int AuthorizationCodeTtlSeconds = 60;
    private static readonly TimeSpan RedirectPatternMatchTimeout = TimeSpan.FromMilliseconds(100);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly ConcurrentDictionary<string, PendingAuthorizeState> _pendingAuthorizations = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, AuthorizationCodeRecord> _authorizationCodes = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Queue<DateTime>> _authorizeRateBuckets = new(StringComparer.OrdinalIgnoreCase);

    [GeneratedRegex("^[A-Za-z0-9_-]{43,128}$", RegexOptions.Compiled)]
    private static partial Regex PkceChallengeOrVerifierRegex();

    [EditorBrowsable(EditorBrowsableState.Never)]
    public int AuthorizationCodeTtlSecondsOverride { get; set; } = AuthorizationCodeTtlSeconds;

    [EditorBrowsable(EditorBrowsableState.Never)]
    public void ResetRateLimiterForTesting() => _authorizeRateBuckets.Clear();

    [EditorBrowsable(EditorBrowsableState.Never)]
    public int RateLimitBucketCountForTesting => _authorizeRateBuckets.Count;

    [EditorBrowsable(EditorBrowsableState.Never)]
    public void FillRateLimitBucketsForTesting(int count)
    {
        var now = DateTime.UtcNow;
        for (var i = 0; i < count; i++)
        {
            var q = new Queue<DateTime>();
            q.Enqueue(now);
            _authorizeRateBuckets[$"198.18.{i / 256}.{i % 256}"] = q;
        }
    }

    public async Task<OAuthAuthorizeStartResult> StartAuthorizeAsync(
        OAuthAuthorizeRequest request,
        CancellationToken ct = default)
    {
        PruneExpiredState();

        if (controlState.IsPaused)
        {
            return new OAuthAuthorizeStartResult(
                HttpStatusCode: 503,
                ReqId: null,
                PollCookieToken: null,
                HtmlBody: null,
                RedirectUrl: null,
                ErrorCode: "temporarily_unavailable",
                ErrorDescription: "Haspra is paused by user.");
        }

        var sourceIp = string.IsNullOrWhiteSpace(request.SourceIp) ? "127.0.0.1" : request.SourceIp.Trim();
        if (IsAuthorizeRateLimited(sourceIp))
        {
            return new OAuthAuthorizeStartResult(
                HttpStatusCode: 429,
                ReqId: null,
                PollCookieToken: null,
                HtmlBody: null,
                RedirectUrl: null,
                ErrorCode: "temporarily_unavailable",
                ErrorDescription: "Too many OAuth authorize requests. Retry after 60 seconds.",
                RetryAfterSeconds: 60);
        }

        if (!string.Equals(request.ResponseType?.Trim(), "code", StringComparison.Ordinal))
        {
            return BadAuthorizeRequest("unsupported_response_type", "Only response_type=code is supported.");
        }

        if (string.IsNullOrWhiteSpace(request.ClientId))
        {
            return BadAuthorizeRequest("invalid_request", "Missing required parameter 'client_id'.");
        }

        var clientCheck = await authService
            .ValidateOAuthClientAsync(request.ClientId.Trim(), null, requireSecret: false, ct)
            .ConfigureAwait(false);
        if (!clientCheck.IsValid)
        {
            return BadAuthorizeRequest("unauthorized_client", "Unknown or invalid OAuth client_id.");
        }

        if (string.IsNullOrWhiteSpace(request.RedirectUri) ||
            !IsAllowedRedirectUri(request.RedirectUri.Trim(), options.Value.OAuth.AllowedRedirectUriPatterns, out var parsedRedirect))
        {
            return BadAuthorizeRequest("invalid_request", "redirect_uri is missing or not permitted by OAuth.AllowedRedirectUriPatterns.");
        }

        if (!string.Equals(request.CodeChallengeMethod?.Trim(), "S256", StringComparison.Ordinal))
        {
            return BadAuthorizeRequest("invalid_request", "PKCE code_challenge_method=S256 is mandatory.");
        }

        if (string.IsNullOrWhiteSpace(request.CodeChallenge) ||
            !PkceChallengeOrVerifierRegex().IsMatch(request.CodeChallenge.Trim()))
        {
            return BadAuthorizeRequest("invalid_request", "Invalid or missing PKCE code_challenge.");
        }

        var scope = NormalizeAndValidateScope(request.Scope);
        if (scope is null)
        {
            return BadAuthorizeRequest("invalid_scope", "Only scope 'mcp:tools' is supported.");
        }

        var clientId = request.ClientId.Trim();
        var redirectUri = request.RedirectUri.Trim();
        var codeChallenge = request.CodeChallenge.Trim();
        var stateParam = request.State;
        var redirectHost = parsedRedirect!.Host;
        var timeoutSeconds = Math.Max(10, options.Value.OAuth.AuthorizeTimeoutSeconds);

        var reqId = "oar_" + Guid.NewGuid().ToString("N")[..16];
        var pollCookieToken = BearerTokenAuthService.GenerateToken("haspra_poll_", 32);
        var expiresUtc = DateTime.UtcNow.AddSeconds(timeoutSeconds);

        var pendingState = new PendingAuthorizeState(
            ReqId: reqId,
            PollCookieTokenHash: BearerTokenAuthService.ComputeSha256Hex(pollCookieToken),
            ClientId: clientId,
            RedirectUri: redirectUri,
            RedirectHost: redirectHost,
            CodeChallenge: codeChallenge,
            Scope: scope,
            StateParam: stateParam,
            ExpiresUtc: expiresUtc);

        _pendingAuthorizations[reqId] = pendingState;

        var oauthPayload = new OAuthApprovalPayloadDto(
            ClientId: clientId,
            ClientName: DetermineClientName(redirectHost),
            RedirectHost: redirectHost,
            RedirectUri: redirectUri,
            Scope: scope,
            PkceMethod: "S256",
            SourceIp: sourceIp,
            AccessTokenTtlHours: options.Value.OAuth.AccessTokenTtlHours,
            RefreshTokenTtlDays: options.Value.OAuth.RefreshTokenTtlDays);

        var approvalSpec = new ApprovalRequestSpec(
            RequestId: reqId,
            Tool: "oauth_authorize",
            Workspace: "oauth",
            Branch: "n/a",
            HighRisk: true,
            HighRiskReason: "OAuth 2.1 authorization always requires manual local approval on 127.0.0.1.",
            SessionScopeOptions: [], // NEVER supports Approve for Session
            OAuthPayload: oauthPayload,
            OverrideTimeoutSeconds: timeoutSeconds);

        // Start Gate 4 wait synchronously up to its first await so MaxPendingOAuthApprovals=3 cap
        // is enforced immediately and the card is already queued before GET /oauth/authorize responds.
        var waitTask = approvalGateService.WaitForApprovalAsync(approvalSpec, onProgressHeartbeat: null, CancellationToken.None);

        if (waitTask.IsCompleted)
        {
            var immediateRes = await waitTask.ConfigureAwait(false);
            if (immediateRes.IsFailure && immediateRes.Error?.ErrorCode == HaspraErrorCodes.ApprovalQueueFull)
            {
                _pendingAuthorizations.TryRemove(reqId, out _);
                return new OAuthAuthorizeStartResult(
                    HttpStatusCode: 429,
                    ReqId: null,
                    PollCookieToken: null,
                    HtmlBody: null,
                    RedirectUrl: null,
                    ErrorCode: HaspraErrorCodes.ApprovalQueueFull,
                    ErrorDescription: immediateRes.Error.Message,
                    RetryAfterSeconds: 30);
            }

            await FinalizePendingAuthorizeAsync(pendingState, immediateRes).ConfigureAwait(false);
        }
        else
        {
            _ = CompleteAuthorizeBackgroundAsync(pendingState, waitTask);
        }

        var html = BuildWaitingPageHtml(
            reqId: reqId,
            adminPort: options.Value.AdminPort,
            redirectHost: redirectHost,
            timeoutSeconds: timeoutSeconds,
            cspNonce: request.CspScriptNonce);

        return new OAuthAuthorizeStartResult(
            HttpStatusCode: 200,
            ReqId: reqId,
            PollCookieToken: pollCookieToken,
            HtmlBody: html,
            RedirectUrl: null,
            ErrorCode: null,
            ErrorDescription: null);
    }

    public Task<OAuthAuthorizeStatusResult> GetAuthorizeStatusAsync(
        string reqId,
        string? pollCookieToken,
        CancellationToken ct = default)
    {
        PruneExpiredState();

        if (string.IsNullOrWhiteSpace(reqId) || !_pendingAuthorizations.TryGetValue(reqId, out var state))
        {
            return Task.FromResult(new OAuthAuthorizeStatusResult(
                HttpStatusCode: 404,
                Status: "not_found",
                Message: "OAuth authorization request not found or expired."));
        }

        if (string.IsNullOrWhiteSpace(pollCookieToken) ||
            !HexHashEquals(SHA256.HashData(Encoding.UTF8.GetBytes(pollCookieToken.Trim())), state.PollCookieTokenHash))
        {
            return Task.FromResult(new OAuthAuthorizeStatusResult(
                HttpStatusCode: 403,
                Status: "forbidden",
                Message: "Missing or invalid authorization session cookie."));
        }

        var snapshot = state.GetSnapshot();
        var remaining = Math.Max(0, (int)Math.Ceiling((state.ExpiresUtc - DateTime.UtcNow).TotalSeconds));
        return Task.FromResult(new OAuthAuthorizeStatusResult(
            HttpStatusCode: 200,
            Status: snapshot.Status,
            RedirectUrl: snapshot.RedirectUrl,
            ExpiresInSeconds: remaining,
            Message: snapshot.Message));
    }

    public async Task<OAuthTokenResponseResult> ExchangeTokenAsync(
        OAuthTokenRequest request,
        CancellationToken ct = default)
    {
        PruneExpiredState();

        var clientCheck = await authService
            .ValidateOAuthClientAsync(request.ClientId ?? string.Empty, request.ClientSecret, requireSecret: true, ct)
            .ConfigureAwait(false);
        if (!clientCheck.IsValid)
        {
            return new OAuthTokenResponseResult(
                HttpStatusCode: 401,
                Error: "invalid_client",
                ErrorDescription: clientCheck.ErrorReason ?? "Client authentication failed.");
        }

        var grantType = (request.GrantType ?? string.Empty).Trim();

        if (string.Equals(grantType, "authorization_code", StringComparison.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(request.Code) ||
                string.IsNullOrWhiteSpace(request.RedirectUri) ||
                string.IsNullOrWhiteSpace(request.CodeVerifier))
            {
                return new OAuthTokenResponseResult(
                    HttpStatusCode: 400,
                    Error: "invalid_request",
                    ErrorDescription: "Parameters 'code', 'redirect_uri', and 'code_verifier' are required.");
            }

            // Single-use atomic consume: even if validation fails below, the code can never be replayed
            if (!_authorizationCodes.TryRemove(request.Code.Trim(), out var codeRecord))
            {
                return new OAuthTokenResponseResult(
                    HttpStatusCode: 400,
                    Error: "invalid_grant",
                    ErrorDescription: "Authorization code is invalid or has already been used.");
            }

            if (codeRecord.ExpiresUtc <= DateTime.UtcNow)
            {
                return new OAuthTokenResponseResult(
                    HttpStatusCode: 400,
                    Error: "invalid_grant",
                    ErrorDescription: "Authorization code has expired.");
            }

            if (!Utf8FixedTimeEquals(request.ClientId!.Trim(), codeRecord.ClientId) ||
                !string.Equals(request.RedirectUri.Trim(), codeRecord.RedirectUri, StringComparison.Ordinal))
            {
                return new OAuthTokenResponseResult(
                    HttpStatusCode: 400,
                    Error: "invalid_grant",
                    ErrorDescription: "client_id or redirect_uri does not match authorization code.");
            }

            var verifier = request.CodeVerifier.Trim();
            if (!PkceChallengeOrVerifierRegex().IsMatch(verifier) ||
                !VerifyPkceS256(verifier, codeRecord.CodeChallenge))
            {
                return new OAuthTokenResponseResult(
                    HttpStatusCode: 400,
                    Error: "invalid_grant",
                    ErrorDescription: "PKCE S256 code_verifier verification failed.");
            }

            var issued = await authService.IssueOAuthSessionAsync(codeRecord.RedirectHost, ct).ConfigureAwait(false);
            await SafeBroadcastAsync("token_status_changed", issued.TokenStatus, ct).ConfigureAwait(false);
            await RecordOAuthAuditAsync(
                tool: "oauth_token",
                decision: "APPROVED",
                gate: 5,
                errorCode: null,
                summary: $"OAuth 2.1 session issued for {codeRecord.RedirectHost}",
                reason: "Authorization code exchanged with PKCE S256").ConfigureAwait(false);

            return new OAuthTokenResponseResult(
                HttpStatusCode: 200,
                AccessToken: issued.AccessToken,
                TokenType: "Bearer",
                ExpiresIn: issued.ExpiresInSeconds,
                RefreshToken: issued.RefreshToken,
                Scope: codeRecord.Scope);
        }

        if (string.Equals(grantType, "refresh_token", StringComparison.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(request.RefreshToken))
            {
                return new OAuthTokenResponseResult(
                    HttpStatusCode: 400,
                    Error: "invalid_request",
                    ErrorDescription: "Parameter 'refresh_token' is required.");
            }

            var refreshRes = await authService.RefreshOAuthSessionAsync(request.RefreshToken.Trim(), ct).ConfigureAwait(false);
            if (refreshRes.TokenStatus is not null)
            {
                await SafeBroadcastAsync("token_status_changed", refreshRes.TokenStatus, ct).ConfigureAwait(false);
            }

            if (!refreshRes.Succeeded)
            {
                if (refreshRes.ReplayDetected)
                {
                    await RecordOAuthAuditAsync(
                        tool: "oauth_token",
                        decision: "BLOCKED",
                        gate: 1,
                        errorCode: HaspraErrorCodes.AuthInvalid,
                        summary: "OAuth refresh token replay detected — session revoked",
                        reason: refreshRes.ErrorDescription ?? "Replay detected").ConfigureAwait(false);
                }

                return new OAuthTokenResponseResult(
                    HttpStatusCode: 400,
                    Error: refreshRes.ErrorCode ?? "invalid_grant",
                    ErrorDescription: refreshRes.ErrorDescription ?? "Invalid refresh token.");
            }

            var issued = refreshRes.Issuance!;
            return new OAuthTokenResponseResult(
                HttpStatusCode: 200,
                AccessToken: issued.AccessToken,
                TokenType: "Bearer",
                ExpiresIn: issued.ExpiresInSeconds,
                RefreshToken: issued.RefreshToken,
                Scope: "mcp:tools");
        }

        return new OAuthTokenResponseResult(
            HttpStatusCode: 400,
            Error: "unsupported_grant_type",
            ErrorDescription: $"Unsupported grant_type '{grantType}'. Supported: authorization_code, refresh_token.");
    }

    public async Task<OAuthRevokeResponseResult> RevokeTokenAsync(
        OAuthRevokeRequest request,
        CancellationToken ct = default)
    {
        var clientCheck = await authService
            .ValidateOAuthClientAsync(request.ClientId ?? string.Empty, request.ClientSecret, requireSecret: true, ct)
            .ConfigureAwait(false);
        if (!clientCheck.IsValid)
        {
            return new OAuthRevokeResponseResult(
                HttpStatusCode: 401,
                Error: "invalid_client",
                ErrorDescription: clientCheck.ErrorReason ?? "Client authentication failed.");
        }

        if (!string.IsNullOrWhiteSpace(request.Token))
        {
            var removed = await authService.RevokeOAuthTokenAsync(request.Token.Trim(), ct).ConfigureAwait(false);
            if (removed)
            {
                var status = await authService.GetStatusAsync(ct).ConfigureAwait(false);
                await SafeBroadcastAsync("token_status_changed", status, ct).ConfigureAwait(false);
                await RecordOAuthAuditAsync(
                    tool: "oauth_revoke",
                    decision: "ALLOWED",
                    gate: 5,
                    errorCode: null,
                    summary: "OAuth 2.1 session revoked via RFC 7009 /oauth/revoke",
                    reason: "Client revoked token").ConfigureAwait(false);
            }
        }

        // RFC 7009 §2.2: Always respond 200 OK even if token was already invalid/expired
        return new OAuthRevokeResponseResult(HttpStatusCode: 200);
    }

    public int ClearPendingAuthorizationCodes()
    {
        var cleared = 0;
        foreach (var key in _authorizationCodes.Keys.ToList())
        {
            if (_authorizationCodes.TryRemove(key, out _))
            {
                cleared++;
            }
        }

        foreach (var kv in _pendingAuthorizations)
        {
            var snap = kv.Value.GetSnapshot();
            if (string.Equals(snap.Status, "approved", StringComparison.Ordinal))
            {
                kv.Value.Complete("rejected", null, "OAuth sessions revoked by owner.");
            }
        }

        return cleared;
    }

    public static bool IsAllowedRedirectUri(
        string redirectUri,
        IReadOnlyList<string> allowedPatterns,
        out Uri? parsedUri)
    {
        parsedUri = null;
        if (string.IsNullOrWhiteSpace(redirectUri) || allowedPatterns is null || allowedPatterns.Count == 0)
            return false;

        if (!Uri.TryCreate(redirectUri, UriKind.Absolute, out var uri))
            return false;

        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            return false;

        if (!string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Fragment))
            return false;

        if (uri.AbsolutePath.Contains("/../", StringComparison.Ordinal) ||
            uri.AbsolutePath.EndsWith("/..", StringComparison.Ordinal))
            return false;

        foreach (var rawPattern in allowedPatterns)
        {
            if (MatchesRedirectPattern(uri, rawPattern))
            {
                parsedUri = uri;
                return true;
            }
        }

        return false;
    }

    public static bool VerifyPkceS256(string codeVerifier, string expectedCodeChallenge)
    {
        var hash = SHA256.HashData(Encoding.ASCII.GetBytes(codeVerifier));
        var computedChallenge = Convert.ToBase64String(hash)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
        return Utf8FixedTimeEquals(computedChallenge, expectedCodeChallenge);
    }

    private async Task CompleteAuthorizeBackgroundAsync(
        PendingAuthorizeState pendingState,
        Task<Result<ApprovalDecisionOutcome>> waitTask)
    {
        try
        {
            var result = await waitTask.ConfigureAwait(false);
            await FinalizePendingAuthorizeAsync(pendingState, result).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            var baseEx = ex.GetBaseException();
            logger.LogError(
                "Unexpected error ({ExceptionType}) while awaiting OAuth Gate 4 approval {ReqId}: {SafeMessage}",
                baseEx.GetType().Name,
                pendingState.ReqId,
                outputRedactor.Redact(baseEx.Message));
            var errParams = new List<(string, string)>
            {
                ("error", "server_error"),
                ("error_description", "Internal authorization error")
            };
            if (!string.IsNullOrEmpty(pendingState.StateParam))
                errParams.Add(("state", pendingState.StateParam!));
            var errRedirect = AppendQueryParams(pendingState.RedirectUri, errParams);
            pendingState.Complete("rejected", errRedirect, "Internal authorization error.");
        }
    }

    private async Task FinalizePendingAuthorizeAsync(
        PendingAuthorizeState pendingState,
        Result<ApprovalDecisionOutcome> gate4Res)
    {
        if (gate4Res.IsSuccess)
        {
            var code = BearerTokenAuthService.GenerateToken("haspra_code_", 32);
            var ttlSec = Math.Max(5, AuthorizationCodeTtlSecondsOverride);
            _authorizationCodes[code] = new AuthorizationCodeRecord(
                Code: code,
                ClientId: pendingState.ClientId,
                RedirectUri: pendingState.RedirectUri,
                RedirectHost: pendingState.RedirectHost,
                CodeChallenge: pendingState.CodeChallenge,
                Scope: pendingState.Scope,
                ExpiresUtc: DateTime.UtcNow.AddSeconds(ttlSec));

            var queryParams = new List<(string, string)> { ("code", code) };
            if (!string.IsNullOrEmpty(pendingState.StateParam))
                queryParams.Add(("state", pendingState.StateParam!));

            var redirectUrl = AppendQueryParams(pendingState.RedirectUri, queryParams);
            pendingState.Complete("approved", redirectUrl, "Approved locally. Redirecting...");

            await RecordOAuthAuditAsync(
                tool: "oauth_authorize",
                decision: "APPROVED",
                gate: 4,
                errorCode: null,
                summary: $"OAuth 2.1 authorization approved for {pendingState.RedirectHost}",
                reason: "Owner approved connection on local dashboard").ConfigureAwait(false);
            return;
        }

        var isTimeout = gate4Res.Error?.ErrorCode == HaspraErrorCodes.ApprovalTimeout;
        var status = isTimeout ? "timeout" : "rejected";
        var description = gate4Res.Error?.Message ?? (isTimeout ? "Authorization timed out." : "Authorization rejected by user.");
        var errParams = new List<(string, string)>
        {
            ("error", "access_denied"),
            ("error_description", description)
        };
        if (!string.IsNullOrEmpty(pendingState.StateParam))
            errParams.Add(("state", pendingState.StateParam!));

        var denyRedirect = AppendQueryParams(pendingState.RedirectUri, errParams);
        pendingState.Complete(status, denyRedirect, description);

        await RecordOAuthAuditAsync(
            tool: "oauth_authorize",
            decision: "REJECTED",
            gate: 4,
            errorCode: gate4Res.Error?.ErrorCode ?? HaspraErrorCodes.ApprovalRejected,
            summary: $"OAuth 2.1 authorization {status} for {pendingState.RedirectHost}",
            reason: description).ConfigureAwait(false);
    }

    private bool IsAuthorizeRateLimited(string sourceIp)
    {
        var now = DateTime.UtcNow;
        var cutoff = now.AddSeconds(-60);

        if (_authorizeRateBuckets.Count >= MaxRateLimitBuckets && !_authorizeRateBuckets.ContainsKey(sourceIp))
        {
            // Evict stale IP buckets to stay bounded at 10,000
            foreach (var kv in _authorizeRateBuckets)
            {
                lock (kv.Value)
                {
                    while (kv.Value.Count > 0 && kv.Value.Peek() < cutoff) kv.Value.Dequeue();
                    if (kv.Value.Count == 0) _authorizeRateBuckets.TryRemove(kv.Key, out _);
                }
            }

            if (_authorizeRateBuckets.Count >= MaxRateLimitBuckets)
            {
                return true;
            }
        }

        var queue = _authorizeRateBuckets.GetOrAdd(sourceIp, _ => new Queue<DateTime>());
        lock (queue)
        {
            while (queue.Count > 0 && queue.Peek() < cutoff) queue.Dequeue();
            if (queue.Count >= AuthorizeRateLimitMaxPerMinute)
            {
                return true;
            }

            queue.Enqueue(now);
            return false;
        }
    }

    private void PruneExpiredState()
    {
        var now = DateTime.UtcNow;
        var stalePendingCutoff = now.AddMinutes(-5);
        foreach (var kv in _pendingAuthorizations)
        {
            if (kv.Value.ExpiresUtc < stalePendingCutoff)
            {
                _pendingAuthorizations.TryRemove(kv.Key, out _);
            }
        }

        foreach (var kv in _authorizationCodes)
        {
            if (kv.Value.ExpiresUtc <= now)
            {
                _authorizationCodes.TryRemove(kv.Key, out _);
            }
        }
    }

    private static bool MatchesRedirectPattern(Uri uri, string rawPattern)
    {
        if (string.IsNullOrWhiteSpace(rawPattern)) return false;
        var pattern = rawPattern.Trim();

        var schemeSep = pattern.IndexOf("://", StringComparison.Ordinal);
        if (schemeSep <= 0) return false;

        var patternScheme = pattern[..schemeSep];
        if (!string.Equals(uri.Scheme, patternScheme, StringComparison.OrdinalIgnoreCase))
            return false;

        var rest = pattern[(schemeSep + 3)..];
        var slashIdx = rest.IndexOf('/');
        var patternAuthority = slashIdx >= 0 ? rest[..slashIdx] : rest;
        var patternPath = slashIdx >= 0 ? rest[slashIdx..] : "/";

        if (!MatchesAuthorityPattern(uri, patternAuthority))
            return false;

        var collapsedPath = patternPath;
        while (collapsedPath.Contains("**", StringComparison.Ordinal))
        {
            collapsedPath = collapsedPath.Replace("**", "*", StringComparison.Ordinal);
        }

        var pathRegex = "^" + Regex.Escape(collapsedPath).Replace(@"\*", ".*") + "$";
        try
        {
            return Regex.IsMatch(
                uri.AbsolutePath,
                pathRegex,
                RegexOptions.CultureInvariant,
                RedirectPatternMatchTimeout);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    private static bool MatchesAuthorityPattern(Uri uri, string patternAuthority)
    {
        if (string.IsNullOrWhiteSpace(patternAuthority)) return false;

        // Pattern with wildcard port, e.g. 127.0.0.1:* or localhost:*
        if (patternAuthority.EndsWith(":*", StringComparison.Ordinal))
        {
            var hostPat = patternAuthority[..^2];
            return MatchesHostPattern(uri.Host, hostPat) && uri.Port is > 0 and <= 65535;
        }

        // Pattern with explicit numeric port, e.g. localhost:3000
        var lastColon = patternAuthority.LastIndexOf(':');
        if (lastColon > 0 && !patternAuthority.EndsWith(']'))
        {
            var hostPat = patternAuthority[..lastColon];
            var portStr = patternAuthority[(lastColon + 1)..];
            return int.TryParse(portStr, out var expectedPort) &&
                   uri.Port == expectedPort &&
                   MatchesHostPattern(uri.Host, hostPat);
        }

        // No port specified in pattern -> require default port for scheme
        if (!uri.IsDefaultPort) return false;
        return MatchesHostPattern(uri.Host, patternAuthority);
    }

    private static bool MatchesHostPattern(string host, string hostPattern)
    {
        if (hostPattern.StartsWith("*.", StringComparison.Ordinal))
        {
            var suffix = hostPattern[1..]; // includes leading '.'
            // Require at least one subdomain label before the suffix
            return host.Length > suffix.Length &&
                   host.EndsWith(suffix, StringComparison.OrdinalIgnoreCase);
        }

        return string.Equals(host, hostPattern, StringComparison.OrdinalIgnoreCase);
    }

    private static string? NormalizeAndValidateScope(string? rawScope)
    {
        if (string.IsNullOrWhiteSpace(rawScope)) return "mcp:tools";
        var scopes = rawScope.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (scopes.Length == 0) return "mcp:tools";
        if (scopes.All(s => string.Equals(s, "mcp:tools", StringComparison.Ordinal)))
            return "mcp:tools";
        return null;
    }

    private static string DetermineClientName(string redirectHost)
    {
        if (redirectHost.EndsWith(".google.com", StringComparison.OrdinalIgnoreCase) ||
            redirectHost.EndsWith(".googleusercontent.com", StringComparison.OrdinalIgnoreCase))
        {
            return "Gemini Web (OAuth 2.1)";
        }

        if (string.Equals(redirectHost, "127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(redirectHost, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            return "Local MCP Client (OAuth 2.1)";
        }

        return $"MCP OAuth Client ({redirectHost})";
    }

    private static string AppendQueryParams(string baseUri, IEnumerable<(string Key, string Value)> parameters)
    {
        var sb = new StringBuilder(baseUri);
        var hasQuery = baseUri.Contains('?', StringComparison.Ordinal);
        foreach (var (key, value) in parameters)
        {
            sb.Append(hasQuery ? '&' : '?');
            hasQuery = true;
            sb.Append(Uri.EscapeDataString(key));
            sb.Append('=');
            sb.Append(Uri.EscapeDataString(value));
        }

        return sb.ToString();
    }

    private static OAuthAuthorizeStartResult BadAuthorizeRequest(string errorCode, string description) =>
        new(400, null, null, null, null, errorCode, description);

    private static string BuildWaitingPageHtml(
        string reqId,
        int adminPort,
        string redirectHost,
        int timeoutSeconds,
        string? cspNonce)
    {
        var safeHost = WebUtility.HtmlEncode(redirectHost);
        var safeReqId = Uri.EscapeDataString(reqId);
        var scriptTag = string.IsNullOrWhiteSpace(cspNonce)
            ? "<script>"
            : $"<script nonce=\"{WebUtility.HtmlEncode(cspNonce)}\">";

        return $$"""
<!DOCTYPE html>
<html lang="en">
<head>
  <meta charset="utf-8" />
  <meta name="viewport" content="width=device-width, initial-scale=1.0" />
  <title>Haspra — Waiting for Local Approval</title>
  <style>
    body { margin: 0; font-family: system-ui, -apple-system, 'Segoe UI', sans-serif; background: #09090b; color: #f4f4f5; display: flex; align-items: center; justify-content: center; min-height: 100vh; }
    .card { max-width: 440px; width: 92%; background: #18181b; border: 1px solid #27272a; border-radius: 12px; padding: 28px; box-shadow: 0 12px 32px rgba(0,0,0,0.45); }
    h1 { margin: 0 0 8px; font-size: 18px; color: #2dd4bf; }
    p { margin: 0 0 14px; font-size: 14px; line-height: 1.5; color: #a1a1aa; }
    .mono { font-family: ui-monospace, Consolas, monospace; color: #e4e4e7; background: #27272a; padding: 2px 6px; border-radius: 4px; }
    #status { font-size: 13px; color: #fbbf24; margin-top: 12px; }
  </style>
</head>
<body>
  <div class="card">
    <h1>Haspra OAuth 2.1 Approval</h1>
    <p>Waiting for local approval on <span class="mono">127.0.0.1:{{adminPort}}</span> for client redirect host <span class="mono">{{safeHost}}</span>.</p>
    <p>Open your local Haspra Admin Dashboard and click <strong>Approve Connection</strong> or <strong>Reject</strong> within {{timeoutSeconds}}s.</p>
    <div id="status">Waiting for local decision...</div>
  </div>
  {{scriptTag}}
    (function () {
      const statusUrl = '/oauth/authorize/{{safeReqId}}/status';
      const statusEl = document.getElementById('status');
      async function poll() {
        try {
          const res = await fetch(statusUrl, { credentials: 'same-origin', cache: 'no-store' });
          if (!res.ok) { statusEl.textContent = 'Session expired or unavailable.'; return; }
          const data = await res.json();
          if (data.status === 'pending') {
            statusEl.textContent = 'Waiting for local approval (' + (data.expiresInSeconds ?? 0) + 's remaining)...';
            setTimeout(poll, 1500);
          } else if (data.redirectUrl) {
            statusEl.textContent = data.message || ('Status: ' + data.status);
            window.location.replace(data.redirectUrl);
          } else {
            statusEl.textContent = data.message || ('Status: ' + data.status);
          }
        } catch {
          setTimeout(poll, 2000);
        }
      }
      setTimeout(poll, 1000);
    })();
  </script>
</body>
</html>
""";
    }

    private async Task RecordOAuthAuditAsync(
        string tool,
        string decision,
        int gate,
        string? errorCode,
        string summary,
        string reason)
    {
        var id = Guid.NewGuid().ToString("N");
        var timestampUtc = DateTime.UtcNow.ToString("O");
        var requestId = Guid.NewGuid().ToString("N")[..12];
        var safeSummary = outputRedactor.Redact(summary);
        var safeReason = outputRedactor.Redact(reason);
        var details = new AuditEntryDetailsDto(DecisionReason: safeReason);
        var detailsJson = outputRedactor.Redact(JsonSerializer.Serialize(details, JsonOptions));

        var entity = new AuditEntryEntity
        {
            Id = id,
            TimestampUtc = timestampUtc,
            RequestId = requestId,
            Tool = tool,
            Workspace = "oauth",
            Decision = decision,
            Gate = gate,
            ErrorCode = errorCode,
            DurationMs = 0,
            Summary = safeSummary,
            DetailsJson = detailsJson
        };

        var dto = new AuditEntryDto(
            Id: id,
            TimestampUtc: timestampUtc,
            RequestId: requestId,
            Tool: tool,
            Workspace: "oauth",
            Decision: decision,
            Gate: gate,
            ErrorCode: errorCode,
            DurationMs: 0,
            Summary: safeSummary,
            Details: details);

        try
        {
            await using var db = await dbContextFactory.CreateDbContextAsync(CancellationToken.None).ConfigureAwait(false);
            db.AuditEntries.Add(entity);
            await db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
            await SafeBroadcastAsync("audit_entry", dto, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            var baseEx = ex.GetBaseException();
            logger.LogError(
                "Failed to persist OAuth audit entry for {Tool} ({ExceptionType}): {SafeMessage}",
                tool,
                baseEx.GetType().Name,
                outputRedactor.Redact(baseEx.Message));
        }
    }

    private async Task SafeBroadcastAsync(string eventName, object payload, CancellationToken ct)
    {
        try
        {
            await broadcaster.PublishAsync(eventName, payload, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            var baseEx = ex.GetBaseException();
            logger.LogDebug(
                "Failed to broadcast SSE event {EventName} from OAuth21Service ({ExceptionType}): {SafeMessage}",
                eventName,
                baseEx.GetType().Name,
                outputRedactor.Redact(baseEx.Message));
        }
    }

    private static bool Utf8FixedTimeEquals(string left, string right)
    {
        var leftBytes = Encoding.UTF8.GetBytes(left);
        var rightBytes = Encoding.UTF8.GetBytes(right);
        return leftBytes.Length == rightBytes.Length &&
               CryptographicOperations.FixedTimeEquals(leftBytes, rightBytes);
    }

    private static bool HexHashEquals(byte[] candidateSha256Bytes, string expectedHex)
    {
        if (string.IsNullOrWhiteSpace(expectedHex) || expectedHex.Length != 64) return false;
        try
        {
            var expectedBytes = Convert.FromHexString(expectedHex);
            return CryptographicOperations.FixedTimeEquals(candidateSha256Bytes, expectedBytes);
        }
        catch { return false; }
    }

    private sealed class PendingAuthorizeState(
        string ReqId,
        string PollCookieTokenHash,
        string ClientId,
        string RedirectUri,
        string RedirectHost,
        string CodeChallenge,
        string Scope,
        string? StateParam,
        DateTime ExpiresUtc)
    {
        private readonly object _sync = new();
        private string _status = "pending";
        private string? _redirectUrl;
        private string? _message = "Waiting for local approval...";

        public string ReqId { get; } = ReqId;
        public string PollCookieTokenHash { get; } = PollCookieTokenHash;
        public string ClientId { get; } = ClientId;
        public string RedirectUri { get; } = RedirectUri;
        public string RedirectHost { get; } = RedirectHost;
        public string CodeChallenge { get; } = CodeChallenge;
        public string Scope { get; } = Scope;
        public string? StateParam { get; } = StateParam;
        public DateTime ExpiresUtc { get; } = ExpiresUtc;

        public void Complete(string status, string? redirectUrl, string? message)
        {
            lock (_sync)
            {
                _status = status;
                _redirectUrl = redirectUrl;
                _message = message;
            }
        }

        public (string Status, string? RedirectUrl, string? Message) GetSnapshot()
        {
            lock (_sync)
            {
                return (_status, _redirectUrl, _message);
            }
        }
    }

    private sealed record AuthorizationCodeRecord(
        string Code,
        string ClientId,
        string RedirectUri,
        string RedirectHost,
        string CodeChallenge,
        string Scope,
        DateTime ExpiresUtc);
}
