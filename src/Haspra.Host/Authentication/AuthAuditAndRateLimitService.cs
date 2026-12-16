using System.Text.Json;
using Haspra.Core.Common;
using Haspra.Core.Data;
using Haspra.Core.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Haspra.Host.Authentication;

public sealed class AuthAuditAndRateLimitService(
    AuthFailureRateLimiter rateLimiter,
    IDbContextFactory<HaspraDbContext> dbContextFactory,
    IHaspraEventBroadcaster broadcaster,
    IOutputRedactor outputRedactor)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public bool IsRateLimited(string clientIp) => rateLimiter.IsRateLimited(clientIp);

    public async Task<bool> RecordAuthFailureAsync(
        string clientIp,
        string tool,
        string workspace,
        string reason)
    {
        var isNowLimited = rateLimiter.RecordFailureAndCheckLimited(clientIp);

        var id = Guid.NewGuid().ToString("N");
        var timestampUtc = DateTime.UtcNow.ToString("O");
        var requestId = Guid.NewGuid().ToString("N")[..12];
        var safeIp = outputRedactor.Redact(clientIp);
        var safeReason = outputRedactor.Redact(reason);
        var safeSummary = outputRedactor.Redact($"Authentication failed from {safeIp}: {safeReason}");
        var detailsDto = new AuditEntryDetailsDto(DecisionReason: safeReason);
        var detailsJson = outputRedactor.Redact(JsonSerializer.Serialize(new
        {
            decisionReason = safeReason,
            clientIp = safeIp
        }, JsonOptions));

        var entity = new AuditEntryEntity
        {
            Id = id,
            TimestampUtc = timestampUtc,
            RequestId = requestId,
            Tool = tool,
            Workspace = workspace,
            Decision = "BLOCKED",
            Gate = 1,
            ErrorCode = HaspraErrorCodes.AuthInvalid,
            DurationMs = 0,
            Summary = safeSummary,
            DetailsJson = detailsJson
        };

        var dto = new AuditEntryDto(
            Id: id,
            TimestampUtc: timestampUtc,
            RequestId: requestId,
            Tool: tool,
            Workspace: workspace,
            Decision: "BLOCKED",
            Gate: 1,
            ErrorCode: HaspraErrorCodes.AuthInvalid,
            DurationMs: 0,
            Summary: safeSummary,
            Details: detailsDto);

        try
        {
            await using var db = await dbContextFactory.CreateDbContextAsync(CancellationToken.None).ConfigureAwait(false);
            db.AuditEntries.Add(entity);
            await db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
        }

        try
        {
            await broadcaster.PublishAsync("audit_entry", dto, CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
        }

        return isNowLimited;
    }
}
