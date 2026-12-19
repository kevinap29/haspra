using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Haspra.Core.Common;
using Microsoft.AspNetCore.Authentication;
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
    AuthAuditAndRateLimitService authAuditRateLimiter,
    IOptions<HaspraOptions> haspraOptions)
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

        var clientIp = ResolveRealClientIp(Context, haspraOptions.Value.TrustCloudflareHeaders);
        if (authAuditRateLimiter.IsRateLimited(clientIp))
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
        if (await authAuditRateLimiter.RecordAuthFailureAsync(clientIp, "http_auth", "global", reason).ConfigureAwait(false))
            Context.Items[RateLimitedItemKey] = true;
    }

    public static string ResolveRealClientIp(HttpContext context, bool trustCloudflareHeaders = true)
    {
        var remoteIp = context.Connection.RemoteIpAddress;
        var isDirectPeerLoopback = context.Items.TryGetValue(DirectPeerIsLoopbackItemKey, out var flag) && flag is bool b
            ? b
            : (remoteIp is null || IPAddress.IsLoopback(remoteIp));

        if (trustCloudflareHeaders &&
            isDirectPeerLoopback &&
            context.Request.Headers.TryGetValue("CF-Connecting-IP", out var cfIp))
        {
            var val = cfIp.ToString().Trim();
            if (val.Length > 0 && val.Length <= 64 && IPAddress.TryParse(val, out var parsedCfIp))
            {
                return parsedCfIp.ToString();
            }
        }

        return remoteIp?.ToString() ?? "127.0.0.1";
    }

    public static bool IsSecureRequest(HttpContext context)
    {
        if (context.Request.IsHttps)
        {
            return true;
        }

        var remoteIp = context.Connection.RemoteIpAddress;
        var isDirectPeerLoopback = context.Items.TryGetValue(DirectPeerIsLoopbackItemKey, out var flag) && flag is bool b
            ? b
            : (remoteIp is null || IPAddress.IsLoopback(remoteIp));

        return isDirectPeerLoopback &&
               string.Equals(
                   context.Request.Headers["X-Forwarded-Proto"].ToString().Trim(),
                   "https",
                   StringComparison.OrdinalIgnoreCase);
    }

    public static string BuildResourceMetadataUrl(string publicMcpUrl)
    {
        if (Uri.TryCreate(publicMcpUrl, UriKind.Absolute, out var uri))
            return $"{uri.GetLeftPart(UriPartial.Authority).TrimEnd('/')}/.well-known/oauth-protected-resource";
        return "http://127.0.0.1:5100/.well-known/oauth-protected-resource";
    }
}
