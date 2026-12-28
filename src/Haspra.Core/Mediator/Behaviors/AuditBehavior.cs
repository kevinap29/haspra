using System.Diagnostics;
using System.Text.Json;
using Haspra.Core.Common;
using Haspra.Core.Data;
using Haspra.Core.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Haspra.Core.Mediator.Behaviors;

public sealed class AuditBehavior<TRequest, TResponse>(
    IHaspraRequestContext requestContext,
    IDbContextFactory<HaspraDbContext> dbContextFactory,
    IOutputRedactor outputRedactor,
    IHaspraEventBroadcaster broadcaster,
    ILogger<AuditBehavior<TRequest, TResponse>> logger)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<TResponse> HandleAsync(
        TRequest request,
        RequestHandlerDelegate<TResponse> next,
        CancellationToken ct = default)
    {
        if (request is not IMcpToolRequest mcpRequest)
        {
            return await next().ConfigureAwait(false);
        }

        var sw = Stopwatch.StartNew();
        var response = await next().ConfigureAwait(false);
        sw.Stop();

        var requestId = requestContext.RequestId;
        var isSuccess = response is not IHaspraResult res || res.IsSuccess;
        var error = (response as IHaspraResult)?.Error;

        var isGate4Rejection = !isSuccess && error?.ErrorCode is
            HaspraErrorCodes.ApprovalRejected or
            HaspraErrorCodes.ApprovalTimeout or
            HaspraErrorCodes.ClientDisconnected;

        var decision = isSuccess
            ? (requestContext.AuditDecision ?? "ALLOWED")
            : (requestContext.AuditDecision ?? (isGate4Rejection ? "REJECTED" : "BLOCKED"));
        var gate = isSuccess ? 5 : Math.Clamp(error?.Gate ?? 2, 1, 5);
        var rawSummary = isSuccess
            ? (requestContext.AuditSummary ?? $"{mcpRequest.ToolName} completed")
            : (requestContext.AuditSummary ?? $"{mcpRequest.ToolName} {(isGate4Rejection ? "rejected" : "blocked")}: {error?.Message ?? "Failed"}");

        var touchedSource = requestContext.AuditTouchedFiles ?? mcpRequest.TargetRelativePaths;
        var redactedSummary = outputRedactor.Redact(rawSummary);
        var isSpillRead = requestContext.AuditIsSpillRead;
        var returnedBytes = Math.Max(0L, requestContext.AuditOutputBytes ?? 0L);
        var rawBytes = isSpillRead ? 0L : Math.Max(returnedBytes, requestContext.AuditRawBytes ?? returnedBytes);

        var detailsDto = new AuditEntryDetailsDto(
            DecisionReason: outputRedactor.Redact(
                requestContext.AuditDecisionReason ?? (isSuccess ? "Read-only auto-allowed" : (error?.Message ?? "Blocked"))),
            TouchedFiles: touchedSource.Select(outputRedactor.Redact).ToArray(),
            OutputBytes: requestContext.AuditOutputBytes,
            OutputCapBytes: requestContext.AuditOutputCapBytes,
            SpillId: isSpillRead ? null : requestContext.AuditSpillId,
            RejectReason: requestContext.AuditRejectReason is null ? null : outputRedactor.Redact(requestContext.AuditRejectReason),
            Command: requestContext.AuditCommand is null ? null : outputRedactor.Redact(requestContext.AuditCommand),
            RawBytes: isSpillRead ? 0L : (rawBytes > 0 ? rawBytes : requestContext.AuditRawBytes),
            IsSpillRead: isSpillRead ? true : null);

        var detailsJson = outputRedactor.Redact(JsonSerializer.Serialize(detailsDto, JsonOptions));

        var id = Guid.NewGuid().ToString("N");
        var timestampUtc = DateTime.UtcNow.ToString("O");
        var workspace = string.IsNullOrWhiteSpace(mcpRequest.WorkspaceAlias) ? "global" : mcpRequest.WorkspaceAlias;

        var entry = new AuditEntryEntity
        {
            Id = id,
            TimestampUtc = timestampUtc,
            RequestId = requestId,
            Tool = mcpRequest.ToolName,
            Workspace = workspace,
            Decision = decision,
            Gate = gate,
            ErrorCode = error?.ErrorCode,
            DurationMs = sw.ElapsedMilliseconds,
            Summary = redactedSummary,
            DetailsJson = detailsJson,
            RawBytes = rawBytes,
            ReturnedBytes = returnedBytes
        };

        var broadcastDto = new AuditEntryDto(
            Id: id,
            TimestampUtc: timestampUtc,
            RequestId: requestId,
            Tool: mcpRequest.ToolName,
            Workspace: workspace,
            Decision: decision,
            Gate: gate,
            ErrorCode: error?.ErrorCode,
            DurationMs: sw.ElapsedMilliseconds,
            Summary: redactedSummary,
            Details: detailsDto);

        try
        {
            await using var db = await dbContextFactory.CreateDbContextAsync(CancellationToken.None).ConfigureAwait(false);
            db.AuditEntries.Add(entry);
            await db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
            await broadcaster.PublishAsync("audit_entry", broadcastDto, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            var baseEx = ex.GetBaseException();
            logger.LogError(
                "Failed to persist audit entry for tool {Tool} ({ExceptionType}): {SafeMessage}",
                mcpRequest.ToolName,
                baseEx.GetType().Name,
                outputRedactor.Redact(baseEx.Message));
        }

        return response;
    }
}
