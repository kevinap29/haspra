using System.Security.Cryptography;
using System.Text;
using Haspra.Core.Common;
using Haspra.Host.Authentication;
using Haspra.Security;
using Microsoft.Extensions.Options;

namespace Haspra.Host.Endpoints;

public static class OAuthEndpoints
{
    public static IEndpointRouteBuilder MapHaspraOAuthEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/oauth/authorize", async (
            HttpContext context,
            IOAuth21Service oauthService,
            IOptions<HaspraOptions> options,
            CancellationToken ct) =>
        {
            var q = context.Request.Query;
            var sourceIp = HaspraMcpBearerAuthenticationHandler.ResolveRealClientIp(context, options.Value.TrustCloudflareHeaders);
            var isSecure = context.Request.IsHttps ||
                           string.Equals(context.Request.Headers["X-Forwarded-Proto"].ToString(), "https", StringComparison.OrdinalIgnoreCase);
            var cspNonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

            var result = await oauthService.StartAuthorizeAsync(
                new OAuthAuthorizeRequest(
                    ResponseType: q["response_type"].FirstOrDefault(),
                    ClientId: q["client_id"].FirstOrDefault(),
                    RedirectUri: q["redirect_uri"].FirstOrDefault(),
                    Scope: q["scope"].FirstOrDefault(),
                    State: q["state"].FirstOrDefault(),
                    CodeChallenge: q["code_challenge"].FirstOrDefault(),
                    CodeChallengeMethod: q["code_challenge_method"].FirstOrDefault(),
                    SourceIp: sourceIp,
                    IsSecureTransport: isSecure,
                    CspScriptNonce: cspNonce),
                ct).ConfigureAwait(false);

            ApplyNoStoreHeaders(context.Response);

            if (result.RetryAfterSeconds.HasValue)
            {
                context.Response.Headers["Retry-After"] = result.RetryAfterSeconds.Value.ToString();
            }

            if (result.HttpStatusCode != StatusCodes.Status200OK || string.IsNullOrEmpty(result.HtmlBody))
            {
                return Results.Json(
                    new
                    {
                        error = result.ErrorCode ?? "invalid_request",
                        error_description = result.ErrorDescription ?? "Authorization request failed."
                    },
                    statusCode: result.HttpStatusCode);
            }

            context.Response.Headers["Content-Security-Policy"] =
                $"default-src 'self'; script-src 'nonce-{cspNonce}'; style-src 'unsafe-inline'; connect-src 'self'; frame-ancestors 'none'";

            context.Response.Cookies.Append(
                OAuth21Service.PollCookieName,
                result.PollCookieToken!,
                new CookieOptions
                {
                    HttpOnly = true,
                    SameSite = SameSiteMode.Lax,
                    Secure = isSecure,
                    Path = $"/oauth/authorize/{result.ReqId}/status",
                    IsEssential = true,
                    MaxAge = TimeSpan.FromMinutes(5)
                });

            return Results.Content(result.HtmlBody, "text/html; charset=utf-8");
        }).AllowAnonymous();

        app.MapGet("/oauth/authorize/{reqId}/status", async (
            string reqId,
            HttpContext context,
            IOAuth21Service oauthService,
            IOptions<HaspraOptions> options,
            AuthAuditAndRateLimitService authAuditRateLimiter,
            CancellationToken ct) =>
        {
            ApplyNoStoreHeaders(context.Response);
            var clientIp = HaspraMcpBearerAuthenticationHandler.ResolveRealClientIp(context, options.Value.TrustCloudflareHeaders);
            if (authAuditRateLimiter.IsRateLimited(clientIp))
            {
                return BuildRateLimitedResult(context.Response);
            }

            context.Request.Cookies.TryGetValue(OAuth21Service.PollCookieName, out var cookieToken);

            var status = await oauthService.GetAuthorizeStatusAsync(reqId, cookieToken, ct).ConfigureAwait(false);
            if (status.HttpStatusCode == StatusCodes.Status403Forbidden)
            {
                await authAuditRateLimiter.RecordAuthFailureAsync(
                    clientIp,
                    "oauth_authorize_status",
                    "oauth",
                    status.Message ?? "Missing or invalid authorization session cookie.").ConfigureAwait(false);
            }

            return Results.Json(
                new
                {
                    status = status.Status,
                    redirectUrl = status.RedirectUrl,
                    expiresInSeconds = status.ExpiresInSeconds,
                    message = status.Message
                },
                statusCode: status.HttpStatusCode);
        }).AllowAnonymous();

        app.MapPost("/oauth/token", async (
            HttpContext context,
            IOAuth21Service oauthService,
            IOptions<HaspraOptions> options,
            AuthAuditAndRateLimitService authAuditRateLimiter,
            CancellationToken ct) =>
        {
            ApplyNoStoreHeaders(context.Response);
            var clientIp = HaspraMcpBearerAuthenticationHandler.ResolveRealClientIp(context, options.Value.TrustCloudflareHeaders);
            if (authAuditRateLimiter.IsRateLimited(clientIp))
            {
                return BuildRateLimitedResult(context.Response);
            }

            if (!context.Request.HasFormContentType)
            {
                return Results.Json(
                    new
                    {
                        error = "invalid_request",
                        error_description = "Content-Type must be application/x-www-form-urlencoded."
                    },
                    statusCode: StatusCodes.Status400BadRequest);
            }

            var form = await context.Request.ReadFormAsync(ct).ConfigureAwait(false);
            var (clientId, clientSecret) = ExtractClientCredentials(context.Request, form);

            var result = await oauthService.ExchangeTokenAsync(
                new OAuthTokenRequest(
                    GrantType: form["grant_type"].FirstOrDefault(),
                    ClientId: clientId,
                    ClientSecret: clientSecret,
                    Code: form["code"].FirstOrDefault(),
                    RedirectUri: form["redirect_uri"].FirstOrDefault(),
                    CodeVerifier: form["code_verifier"].FirstOrDefault(),
                    RefreshToken: form["refresh_token"].FirstOrDefault()),
                ct).ConfigureAwait(false);

            if (result.HttpStatusCode != StatusCodes.Status200OK)
            {
                if (result.HttpStatusCode == StatusCodes.Status401Unauthorized)
                {
                    context.Response.Headers["WWW-Authenticate"] = "Basic realm=\"haspra\"";
                    await authAuditRateLimiter.RecordAuthFailureAsync(
                        clientIp,
                        "oauth_token",
                        "oauth",
                        result.ErrorDescription ?? "Client authentication failed.").ConfigureAwait(false);
                }

                return Results.Json(
                    new
                    {
                        error = result.Error ?? "invalid_request",
                        error_description = result.ErrorDescription ?? "Token request failed."
                    },
                    statusCode: result.HttpStatusCode);
            }

            return Results.Json(
                new
                {
                    access_token = result.AccessToken,
                    token_type = result.TokenType ?? "Bearer",
                    expires_in = result.ExpiresIn,
                    refresh_token = result.RefreshToken,
                    scope = result.Scope ?? "mcp:tools"
                },
                statusCode: StatusCodes.Status200OK);
        }).AllowAnonymous();

        app.MapPost("/oauth/revoke", async (
            HttpContext context,
            IOAuth21Service oauthService,
            IOptions<HaspraOptions> options,
            AuthAuditAndRateLimitService authAuditRateLimiter,
            CancellationToken ct) =>
        {
            ApplyNoStoreHeaders(context.Response);
            var clientIp = HaspraMcpBearerAuthenticationHandler.ResolveRealClientIp(context, options.Value.TrustCloudflareHeaders);
            if (authAuditRateLimiter.IsRateLimited(clientIp))
            {
                return BuildRateLimitedResult(context.Response);
            }

            if (!context.Request.HasFormContentType)
            {
                return Results.Json(
                    new
                    {
                        error = "invalid_request",
                        error_description = "Content-Type must be application/x-www-form-urlencoded."
                    },
                    statusCode: StatusCodes.Status400BadRequest);
            }

            var form = await context.Request.ReadFormAsync(ct).ConfigureAwait(false);
            var (clientId, clientSecret) = ExtractClientCredentials(context.Request, form);

            var result = await oauthService.RevokeTokenAsync(
                new OAuthRevokeRequest(
                    ClientId: clientId,
                    ClientSecret: clientSecret,
                    Token: form["token"].FirstOrDefault(),
                    TokenTypeHint: form["token_type_hint"].FirstOrDefault()),
                ct).ConfigureAwait(false);

            if (result.HttpStatusCode != StatusCodes.Status200OK)
            {
                if (result.HttpStatusCode == StatusCodes.Status401Unauthorized)
                {
                    context.Response.Headers["WWW-Authenticate"] = "Basic realm=\"haspra\"";
                    await authAuditRateLimiter.RecordAuthFailureAsync(
                        clientIp,
                        "oauth_revoke",
                        "oauth",
                        result.ErrorDescription ?? "Client authentication failed.").ConfigureAwait(false);
                }

                return Results.Json(
                    new
                    {
                        error = result.Error ?? "invalid_client",
                        error_description = result.ErrorDescription ?? "Revocation request failed."
                    },
                    statusCode: result.HttpStatusCode);
            }

            return Results.Ok(new { revoked = true });
        }).AllowAnonymous();

        return app;
    }

    private static (string? ClientId, string? ClientSecret) ExtractClientCredentials(
        HttpRequest request,
        IFormCollection form)
    {
        // Support RFC 6749 client_secret_basic (Authorization: Basic ...) and client_secret_post (form body)
        if (request.Headers.TryGetValue("Authorization", out var authValues))
        {
            var auth = authValues.ToString().Trim();
            if (auth.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
            {
                var encoded = auth["Basic ".Length..].Trim();
                try
                {
                    var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(encoded));
                    var sep = decoded.IndexOf(':');
                    if (sep > 0)
                    {
                        var basicId = Uri.UnescapeDataString(decoded[..sep]);
                        var basicSecret = Uri.UnescapeDataString(decoded[(sep + 1)..]);
                        return (basicId, basicSecret);
                    }
                }
                catch
                {
                    return (null, null);
                }
            }
        }

        return (form["client_id"].FirstOrDefault(), form["client_secret"].FirstOrDefault());
    }

    private static IResult BuildRateLimitedResult(HttpResponse response)
    {
        response.Headers["Retry-After"] = "60";
        return Results.Json(
            new
            {
                error = "temporarily_unavailable",
                error_description = "Too many failed authentication attempts. Retry after 60 seconds."
            },
            statusCode: StatusCodes.Status429TooManyRequests);
    }

    private static void ApplyNoStoreHeaders(HttpResponse response)
    {
        response.Headers["Cache-Control"] = "no-store";
        response.Headers["Pragma"] = "no-cache";
        response.Headers["X-Content-Type-Options"] = "nosniff";
        response.Headers["Referrer-Policy"] = "no-referrer";
    }
}
