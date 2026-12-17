using Haspra.Core.Common;
using Haspra.Core.Features.Security;
using Haspra.Core.Mediator;
using Haspra.Host.Services;
using Microsoft.Extensions.Options;

namespace Haspra.Host.Endpoints;

public static class DiscoveryAndHealthEndpoints
{
    public static IEndpointRouteBuilder MapHaspraDiscoveryAndHealth(this IEndpointRouteBuilder app)
    {
        app.MapGet("/healthz", () => Results.Ok(new { status = "ok" })).AllowAnonymous();

        static IResult ProtectedResourceHandler(IOptions<HaspraOptions> opts)
        {
            var publicUrl = opts.Value.PublicMcpUrl;
            var origin = GetOrigin(publicUrl);
            return Results.Ok(new
            {
                resource = publicUrl,
                authorization_servers = new[] { origin },
                bearer_methods_supported = new[] { "header" },
                scopes_supported = new[] { "mcp:tools" }
            });
        }

        app.MapGet("/.well-known/oauth-protected-resource", ProtectedResourceHandler).AllowAnonymous();
        app.MapGet("/.well-known/oauth-protected-resource/mcp", ProtectedResourceHandler).AllowAnonymous();

        app.MapGet("/.well-known/oauth-authorization-server", (IOptions<HaspraOptions> opts) =>
        {
            var origin = GetOrigin(opts.Value.PublicMcpUrl);
            return Results.Ok(new
            {
                issuer = origin,
                authorization_endpoint = $"{origin}/oauth/authorize",
                token_endpoint = $"{origin}/oauth/token",
                revocation_endpoint = $"{origin}/oauth/revoke",
                response_types_supported = new[] { "code" },
                grant_types_supported = new[] { "authorization_code", "refresh_token" },
                token_endpoint_auth_methods_supported = new[] { "client_secret_post", "client_secret_basic" },
                code_challenge_methods_supported = new[] { "S256" },
                scopes_supported = new[] { "mcp:tools" }
            });
        }).AllowAnonymous();

        app.MapGet("/admin/api/health", (AdminNonceProvider _) =>
            Results.Ok(new
            {
                status = "ok",
                phase = 3,
                csrfHeader = "X-Haspra-Csrf",
                version = HaspraVersion.DisplayVersion
            })).AllowAnonymous();

        app.MapPost("/admin/api/controls/pause", async (PauseToggleRequest body, IMediator mediator, CancellationToken ct) =>
        {
            var result = await mediator.SendAsync(new SetPausedCommand(body.Paused), ct).ConfigureAwait(false);
            return result.IsSuccess
                ? Results.Ok(new { isPaused = result.Value!.IsPaused })
                : Results.BadRequest(new { errorCode = result.Error!.ErrorCode, message = result.Error.Message });
        }).AllowAnonymous();

        return app;
    }

    private static string GetOrigin(string publicMcpUrl)
    {
        if (Uri.TryCreate(publicMcpUrl, UriKind.Absolute, out var uri))
            return uri.GetLeftPart(UriPartial.Authority).TrimEnd('/');
        return "http://127.0.0.1:5100";
    }

    public sealed record PauseToggleRequest(bool Paused);
}
