using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Haspra.Core.Common;
using Haspra.Core.Data;
using Haspra.Core.Data.Entities;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Haspra.Host.Authentication;

public sealed class HaspraMcpBearerAuthenticationOptions : AuthenticationSchemeOptions
{
    public const string SchemeName = "HaspraMcpBearer";
}

public sealed class HaspraMcpBearerAuthenticationHandler(
    IOptionsMonitor<HaspraMcpBearerAuthenticationOptions> schemeOptions,
    ILoggerFactory loggerFactory,
    UrlEncoder encoder,
    IBearerTokenAuthService tokenAuthService,
    AuthFailureRateLimiter rateLimiter,
    IOptions<HaspraOptions> haspraOptions,
    IDbContextFactory<HaspraDbContext> dbContextFactory)
    : AuthenticationHandler<HaspraMcpBearerAuthenticationOptions>(schemeOptions, loggerFactory, encoder)
{
    public const string DirectPeerIsLoopbackItemKey = "Haspra.DirectPeerIsLoopback";
    private const string RateLimitedItemKey = "Haspra.AuthRateLimited";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Path.StartsWithSegments("/mcp", StringComparison.OrdinalIgnoreCase))
        {
            return AuthenticateResult.NoResult();
        }

        var clientIp = ResolveRealClientIp(Context);
        if (rateLimiter.IsRateLimited(clientIp))
        {
            Context.Items[RateLimitedItemKey] = true;
            return AuthenticateResult.Fail("Rate limit exceeded.");
        }

        if (!Request.Headers.TryGetValue("Authorization", out var authHeaderValues))
        {
            await RecordAuthFailureAsync(clientIp, "Missing Authorization header.").ConfigureAwait(false);
            return AuthenticateResult.Fail("Missing Authorization header.");
        }

        var authHeader = authHeaderValues.ToString();
        if (!authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            await RecordAuthFailureAsync(clientIp, "Authorization header must use Bearer scheme.").ConfigureAwait(false);
            return AuthenticateResult.Fail("Invalid Authorization scheme.");
        }

        var token = authHeader["Bearer ".Length..].Trim();
        var result = await tokenAuthService.ValidateBearerTokenAsync(token, Context.RequestAborted).ConfigureAwait(false);
        if (!result.IsAuthenticated)
        {
            await RecordAuthFailureAsync(clientIp, result.ErrorReason ?? "Invalid token.").ConfigureAwait(false);
            return AuthenticateResult.Fail(result.ErrorReason ?? "Invalid token.");
        }

        var claims = new[]
        {
            new Claim(ClaimTypes.Name, result.Fingerprint ?? "haspra-client"),
            new Claim("haspra_token_kind", result.TokenKind.ToString())
        };
        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name));
        return AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name));
    }

    protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        if (Context.Items.ContainsKey(RateLimitedItemKey))
        {
            Response.StatusCode = StatusCodes.Status429TooManyRequests;
            Response.Headers["Retry-After"] = "60";
            Response.ContentType = "application/json";
            await Response.WriteAsync(JsonSerializer.Serialize(new
            {
                errorCode = HaspraErrorCodes.AuthInvalid,
                gate = 1,
                message = "Too many failed authentication attempts. Retry after 60 seconds.",
                retryable = true
            }, JsonOptions)).ConfigureAwait(false);
            return;
        }

        var metadataUrl = BuildResourceMetadataUrl(haspraOptions.Value.PublicMcpUrl);
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        Response.Headers["WWW-Authenticate"] = $"Bearer resource_metadata=\"{metadataUrl}\"";
        Response.ContentType = "application/json";

        await Response.WriteAsync(JsonSerializer.Serialize(new
        {
            errorCode = HaspraErrorCodes.AuthInvalid,
            gate = 1,
            message = "Unauthorized: valid Bearer token required.",
            retryable = false
        }, JsonOptions)).ConfigureAwait(false);
    }

    private async Task RecordAuthFailureAsync(string clientIp, string reason)
    {
        if (rateLimiter.RecordFailureAndCheckLimited(clientIp))
            Context.Items[RateLimitedItemKey] = true;

        try
        {
            await using var db = await dbContextFactory.CreateDbContextAsync(CancellationToken.None).ConfigureAwait(false);
            db.AuditEntries.Add(new AuditEntryEntity
            {
                Id = Guid.NewGuid().ToString("N"),
                TimestampUtc = DateTime.UtcNow.ToString("O"),
                RequestId = Guid.NewGuid().ToString("N")[..12],
                Tool = "http_auth",
                Workspace = "global",
                Decision = "BLOCKED",
                Gate = 1,
                ErrorCode = HaspraErrorCodes.AuthInvalid,
                DurationMs = 0,
                Summary = $"Authentication failed from {clientIp}: {reason}",
                DetailsJson = JsonSerializer.Serialize(new { decisionReason = reason, clientIp }, JsonOptions)
            });
            await db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch { }
    }

    public static string ResolveRealClientIp(HttpContext context)
    {
        var remoteIp = context.Connection.RemoteIpAddress;
        var isDirectPeerLoopback = context.Items.TryGetValue(DirectPeerIsLoopbackItemKey, out var flag) && flag is bool b
            ? b
            : (remoteIp is null || IPAddress.IsLoopback(remoteIp));

        if (isDirectPeerLoopback && context.Request.Headers.TryGetValue("CF-Connecting-IP", out var cfIp))
        {
            var val = cfIp.ToString().Trim();
            if (!string.IsNullOrWhiteSpace(val)) return val;
        }

        return remoteIp?.ToString() ?? "127.0.0.1";
    }

    public static string BuildResourceMetadataUrl(string publicMcpUrl)
    {
        if (Uri.TryCreate(publicMcpUrl, UriKind.Absolute, out var uri))
            return $"{uri.GetLeftPart(UriPartial.Authority).TrimEnd('/')}/.well-known/oauth-protected-resource";
        return "http://127.0.0.1:5100/.well-known/oauth-protected-resource";
    }
}
