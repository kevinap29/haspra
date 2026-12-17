using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Haspra.Core.Common;
using Haspra.Host.Services;
using Microsoft.Extensions.Options;

namespace Haspra.Host.Middleware;

public sealed class DualPortSecurityMiddleware(
    RequestDelegate next,
    IOptions<HaspraOptions> options,
    AdminNonceProvider nonceProvider)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    internal static bool IsAdminPortRequest(HttpContext context, HaspraOptions opts)
    {
        var localPort = context.Connection.LocalPort;
        var path = context.Request.Path.Value ?? "/";

        return localPort == opts.AdminPort ||
               (localPort == 0 && (context.Request.Host.Port == opts.AdminPort ||
                                   (path.StartsWith("/admin", StringComparison.OrdinalIgnoreCase) &&
                                    context.Request.Host.Port != opts.McpPort)));
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var opts = options.Value;
        var localPort = context.Connection.LocalPort;
        var path = context.Request.Path.Value ?? "/";

        var isAdminPort = IsAdminPortRequest(context, opts);
        var isMcpPort = localPort == opts.McpPort || (localPort == 0 && !isAdminPort);

        if (isMcpPort && !isAdminPort)
        {
            if (!await EnforceMcpPortRulesAsync(context, opts, path).ConfigureAwait(false)) return;
        }
        else if (isAdminPort)
        {
            if (!await EnforceAdminPortRulesAsync(context, opts, path).ConfigureAwait(false)) return;
        }
        else
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        await next(context).ConfigureAwait(false);
    }

    private static async Task<bool> EnforceMcpPortRulesAsync(HttpContext context, HaspraOptions opts, string path)
    {
        var isAllowedMcpRoute =
            path.Equals("/mcp", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("/mcp/", StringComparison.OrdinalIgnoreCase) ||
            path.Equals("/healthz", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("/.well-known/oauth-", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("/oauth/", StringComparison.OrdinalIgnoreCase);

        if (!isAllowedMcpRoute)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return false;
        }

        var reqHost = context.Request.Host.Host;
        if (opts.AllowedHosts.Count > 0 &&
            (string.IsNullOrWhiteSpace(reqHost) ||
             !opts.AllowedHosts.Any(h => string.Equals(h, reqHost, StringComparison.OrdinalIgnoreCase))))
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await WriteErrorAsync(context, HaspraErrorCodes.ValidationFailed, "Host header is missing or not in AllowedHosts.").ConfigureAwait(false);
            return false;
        }

        if (context.Request.Headers.TryGetValue("Origin", out var originValues))
        {
            var origin = originValues.ToString().Trim();
            if (!string.IsNullOrEmpty(origin) &&
                !opts.AllowedOrigins.Any(o => string.Equals(o, origin, StringComparison.OrdinalIgnoreCase)))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await WriteErrorAsync(context, HaspraErrorCodes.ValidationFailed, "Origin is not permitted by AllowedOrigins.").ConfigureAwait(false);
                return false;
            }
        }

        if (context.Request.ContentLength.HasValue && context.Request.ContentLength.Value > opts.MaxRequestBodyBytes)
        {
            context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            await WriteErrorAsync(context, HaspraErrorCodes.PayloadTooLarge, "Request body exceeds MaxRequestBodyBytes.").ConfigureAwait(false);
            return false;
        }

        return true;
    }

    private async Task<bool> EnforceAdminPortRulesAsync(HttpContext context, HaspraOptions opts, string path)
    {
        if (path != "/" && !path.StartsWith("/admin", StringComparison.OrdinalIgnoreCase))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return false;
        }

        var hostValue = context.Request.Host.Value;
        if (!opts.AllowedAdminHosts.Any(h => string.Equals(h, hostValue, StringComparison.OrdinalIgnoreCase)))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await WriteErrorAsync(context, HaspraErrorCodes.ValidationFailed, "Host header is not allowed on Admin port.").ConfigureAwait(false);
            return false;
        }

        context.Response.Headers.Remove("Access-Control-Allow-Origin");
        context.Response.Headers["X-Content-Type-Options"] = "nosniff";
        context.Response.Headers["Cache-Control"] = "no-store";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
        context.Response.Headers["Cross-Origin-Resource-Policy"] = "same-origin";
        context.Response.Headers["Content-Security-Policy"] =
            $"default-src 'self'; script-src 'self' 'nonce-{nonceProvider.CspScriptNonce}'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; connect-src 'self'; frame-ancestors 'none'";

        if (path.StartsWith("/admin/assets", StringComparison.OrdinalIgnoreCase))
        {
            if (context.Request.Headers.TryGetValue("Sec-Fetch-Site", out var assetSfs) &&
                string.Equals(assetSfs.ToString().Trim(), "cross-site", StringComparison.OrdinalIgnoreCase))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await WriteErrorAsync(context, HaspraErrorCodes.ValidationFailed, "Cross-site requests to Admin assets are forbidden.").ConfigureAwait(false);
                return false;
            }
        }

        if (path.StartsWith("/admin/api", StringComparison.OrdinalIgnoreCase))
        {
            if (context.Request.Headers.TryGetValue("Sec-Fetch-Site", out var sfs) &&
                string.Equals(sfs.ToString().Trim(), "cross-site", StringComparison.OrdinalIgnoreCase))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await WriteErrorAsync(context, HaspraErrorCodes.ValidationFailed, "Cross-site requests to Admin API are forbidden.").ConfigureAwait(false);
                return false;
            }

            var method = context.Request.Method;
            if (HttpMethods.IsPost(method) || HttpMethods.IsPut(method) || HttpMethods.IsDelete(method))
            {
                if (context.Request.Headers.TryGetValue("Origin", out var originVals))
                {
                    var origin = originVals.ToString().Trim();
                    if (!string.IsNullOrEmpty(origin) && !IsAllowedAdminOrigin(origin, opts.AllowedAdminHosts))
                    {
                        context.Response.StatusCode = StatusCodes.Status403Forbidden;
                        await WriteErrorAsync(context, HaspraErrorCodes.ValidationFailed, "Cross-origin mutation is forbidden.").ConfigureAwait(false);
                        return false;
                    }
                }

                if (!context.Request.Headers.TryGetValue("X-Haspra-Csrf", out var csrfVals) ||
                    !FixedTimeEqualsUtf8(csrfVals.ToString().Trim(), nonceProvider.CsrfNonce))
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    await WriteErrorAsync(context, HaspraErrorCodes.CsrfInvalid,
                        "Haspra restarted or CSRF nonce is invalid — refresh the page to renew the admin session.").ConfigureAwait(false);
                    return false;
                }

                var hasBody = context.Request.ContentLength is > 0 || context.Request.Headers.TransferEncoding.Count > 0;
                var hasContentType = !string.IsNullOrWhiteSpace(context.Request.ContentType);
                if ((hasBody || hasContentType) &&
                    (!hasContentType ||
                     !context.Request.ContentType!.Contains("application/json", StringComparison.OrdinalIgnoreCase)))
                {
                    context.Response.StatusCode = StatusCodes.Status415UnsupportedMediaType;
                    await WriteErrorAsync(context, HaspraErrorCodes.ValidationFailed, "Content-Type must be application/json.").ConfigureAwait(false);
                    return false;
                }
            }
        }

        return true;
    }

    private static bool FixedTimeEqualsUtf8(string left, string right)
    {
        var leftBytes = Encoding.UTF8.GetBytes(left);
        var rightBytes = Encoding.UTF8.GetBytes(right);
        return leftBytes.Length == rightBytes.Length &&
               CryptographicOperations.FixedTimeEquals(leftBytes, rightBytes);
    }

    private static bool IsAllowedAdminOrigin(string origin, IReadOnlyList<string> allowedAdminHosts)
    {
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return false;
        return allowedAdminHosts.Any(h => string.Equals(h, uri.Authority, StringComparison.OrdinalIgnoreCase));
    }

    private static Task WriteErrorAsync(HttpContext context, string errorCode, string message)
    {
        context.Response.ContentType = "application/json";
        return context.Response.WriteAsync(JsonSerializer.Serialize(new { errorCode, message }, JsonOptions));
    }
}
