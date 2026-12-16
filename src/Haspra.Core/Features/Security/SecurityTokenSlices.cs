using System.Text.Json;
using FluentValidation;
using Haspra.Core.Common;
using Haspra.Core.Data;
using Haspra.Core.Data.Entities;
using Haspra.Core.Mediator;
using Microsoft.EntityFrameworkCore;

namespace Haspra.Core.Features.Security;

public sealed record RotateOAuthSecretCommand(string Mode) : IRequest<Result<OAuthClientSecretRotationResult>>;

public sealed class RotateOAuthSecretCommandValidator : AbstractValidator<RotateOAuthSecretCommand>
{
    public RotateOAuthSecretCommandValidator()
    {
        RuleFor(x => x.Mode)
            .NotEmpty()
            .Must(m => m is not null && m.Trim().ToLowerInvariant() is "grace_10m" or "revoke_now")
            .WithMessage("Mode must be 'grace_10m' or 'revoke_now'.");
    }
}

public sealed class RotateOAuthSecretHandler(
    IBearerTokenAuthService authService,
    IHaspraEventBroadcaster broadcaster,
    IDbContextFactory<HaspraDbContext> dbContextFactory,
    IHaspraRequestContext requestContext)
    : IRequestHandler<RotateOAuthSecretCommand, Result<OAuthClientSecretRotationResult>>
{
    public async Task<Result<OAuthClientSecretRotationResult>> HandleAsync(
        RotateOAuthSecretCommand request,
        CancellationToken ct = default)
    {
        var mode = request.Mode.Trim().ToLowerInvariant();
        var rotated = await authService.RotateOAuthClientSecretAsync(mode, ct).ConfigureAwait(false);
        await broadcaster.PublishAsync("token_status_changed", rotated.TokenStatus, ct).ConfigureAwait(false);
        await SecurityAuditWriter.WriteAsync(
            dbContextFactory,
            broadcaster,
            requestContext.RequestId,
            "oauth_rotate_secret",
            $"Rotated OAuth 2.1 client secret ({mode})",
            $"New fingerprint: {rotated.TokenStatus.OAuth.ClientSecretFingerprint}").ConfigureAwait(false);

        return Result<OAuthClientSecretRotationResult>.Success(rotated);
    }
}

public sealed record RevokePreviousOAuthSecretCommand() : IRequest<Result<TokenStatusDto>>;

public sealed class RevokePreviousOAuthSecretHandler(
    IBearerTokenAuthService authService,
    IHaspraEventBroadcaster broadcaster)
    : IRequestHandler<RevokePreviousOAuthSecretCommand, Result<TokenStatusDto>>
{
    public async Task<Result<TokenStatusDto>> HandleAsync(
        RevokePreviousOAuthSecretCommand request,
        CancellationToken ct = default)
    {
        var status = await authService.RevokePreviousOAuthClientSecretAsync(ct).ConfigureAwait(false);
        await broadcaster.PublishAsync("token_status_changed", status, ct).ConfigureAwait(false);
        return Result<TokenStatusDto>.Success(status);
    }
}

public sealed record RevokeOAuthSessionsCommand() : IRequest<Result<OAuthSessionsRevocationResult>>;

public sealed class RevokeOAuthSessionsHandler(
    IBearerTokenAuthService authService,
    IOAuth21Service oauth21Service,
    IHaspraEventBroadcaster broadcaster,
    IDbContextFactory<HaspraDbContext> dbContextFactory,
    IHaspraRequestContext requestContext)
    : IRequestHandler<RevokeOAuthSessionsCommand, Result<OAuthSessionsRevocationResult>>
{
    public async Task<Result<OAuthSessionsRevocationResult>> HandleAsync(
        RevokeOAuthSessionsCommand request,
        CancellationToken ct = default)
    {
        var res = await authService.RevokeAllOAuthSessionsAsync(ct).ConfigureAwait(false);
        oauth21Service.ClearPendingAuthorizationCodes();
        await broadcaster.PublishAsync("token_status_changed", res.TokenStatus, ct).ConfigureAwait(false);
        await SecurityAuditWriter.WriteAsync(
            dbContextFactory,
            broadcaster,
            requestContext.RequestId,
            "oauth_revoke_sessions",
            $"Revoked {res.RevokedCount} active OAuth 2.1 session(s)",
            "Owner revoked all active OAuth sessions").ConfigureAwait(false);

        return Result<OAuthSessionsRevocationResult>.Success(res);
    }
}

public sealed record RotateTokenCommand(string Mode) : IRequest<Result<StaticTokenRotationResult>>;

public sealed class RotateTokenCommandValidator : AbstractValidator<RotateTokenCommand>
{
    public RotateTokenCommandValidator()
    {
        RuleFor(x => x.Mode)
            .NotEmpty()
            .Must(m => m is not null && m.Trim().ToLowerInvariant() is "grace_10m" or "revoke_now")
            .WithMessage("Mode must be 'grace_10m' or 'revoke_now'.");
    }
}

public sealed class RotateTokenHandler(
    IBearerTokenAuthService authService,
    IHaspraEventBroadcaster broadcaster,
    IDbContextFactory<HaspraDbContext> dbContextFactory,
    IHaspraRequestContext requestContext)
    : IRequestHandler<RotateTokenCommand, Result<StaticTokenRotationResult>>
{
    public async Task<Result<StaticTokenRotationResult>> HandleAsync(
        RotateTokenCommand request,
        CancellationToken ct = default)
    {
        var mode = request.Mode.Trim().ToLowerInvariant();
        var rotated = await authService.RotateStaticTokenAsync(mode, ct).ConfigureAwait(false);
        await broadcaster.PublishAsync("token_status_changed", rotated.TokenStatus, ct).ConfigureAwait(false);
        await SecurityAuditWriter.WriteAsync(
            dbContextFactory,
            broadcaster,
            requestContext.RequestId,
            "token_rotate",
            $"Rotated Static Bearer PAT ({mode})",
            $"New fingerprint: {rotated.TokenStatus.ActiveFingerprint}").ConfigureAwait(false);

        return Result<StaticTokenRotationResult>.Success(rotated);
    }
}

public sealed record RevokePreviousTokenCommand() : IRequest<Result<TokenStatusDto>>;

public sealed class RevokePreviousTokenHandler(
    IBearerTokenAuthService authService,
    IHaspraEventBroadcaster broadcaster)
    : IRequestHandler<RevokePreviousTokenCommand, Result<TokenStatusDto>>
{
    public async Task<Result<TokenStatusDto>> HandleAsync(
        RevokePreviousTokenCommand request,
        CancellationToken ct = default)
    {
        var status = await authService.RevokePreviousStaticTokenAsync(ct).ConfigureAwait(false);
        await broadcaster.PublishAsync("token_status_changed", status, ct).ConfigureAwait(false);
        return Result<TokenStatusDto>.Success(status);
    }
}

internal static class SecurityAuditWriter
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static async Task WriteAsync(
        IDbContextFactory<HaspraDbContext> dbContextFactory,
        IHaspraEventBroadcaster broadcaster,
        string requestId,
        string tool,
        string summary,
        string decisionReason)
    {
        var id = Guid.NewGuid().ToString("N");
        var timestampUtc = DateTime.UtcNow.ToString("O");
        var details = new AuditEntryDetailsDto(DecisionReason: decisionReason);
        var detailsJson = JsonSerializer.Serialize(details, JsonOptions);

        var entity = new AuditEntryEntity
        {
            Id = id,
            TimestampUtc = timestampUtc,
            RequestId = requestId,
            Tool = tool,
            Workspace = "global",
            Decision = "ALLOWED",
            Gate = 5,
            ErrorCode = null,
            DurationMs = 0,
            Summary = summary,
            DetailsJson = detailsJson
        };

        var dto = new AuditEntryDto(
            Id: id,
            TimestampUtc: timestampUtc,
            RequestId: requestId,
            Tool: tool,
            Workspace: "global",
            Decision: "ALLOWED",
            Gate: 5,
            ErrorCode: null,
            DurationMs: 0,
            Summary: summary,
            Details: details);

        try
        {
            await using var db = await dbContextFactory.CreateDbContextAsync(CancellationToken.None).ConfigureAwait(false);
            db.AuditEntries.Add(entity);
            await db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
            await broadcaster.PublishAsync("audit_entry", dto, CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
        }
    }
}
