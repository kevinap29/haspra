using System.Diagnostics;
using System.Text.Json;
using Haspra.Core.Common;
using Haspra.Core.Data;
using Haspra.Core.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Haspra.Core.Mediator.Behaviors;

public sealed class AuditBehavior<TRequest, TResponse>(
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

        var requestId = Guid.NewGuid().ToString("N")[..12];
        var isSuccess = response is not IHaspraResult res || res.IsSuccess;
        var error = (response as IHaspraResult)?.Error;

        var decision = isSuccess ? "ALLOWED" : "BLOCKED";
        var gate = isSuccess ? 5 : Math.Clamp(error?.Gate ?? 2, 1, 5);
        var rawSummary = isSuccess
            ? $"{mcpRequest.ToolName} completed"
            : $"{mcpRequest.ToolName} blocked: {error?.Message ?? "Failed"}";

        var redactedSummary = outputRedactor.Redact(rawSummary);
        var detailsObj = new
        {
            decisionReason = outputRedactor.Redact(isSuccess ? "Read-only auto-allowed" : (error?.Message ?? "Blocked")),
            touchedFiles = mcpRequest.TargetRelativePaths.Select(outputRedactor.Redact).ToArray()
        };
        var detailsJson = outputRedactor.Redact(JsonSerializer.Serialize(detailsObj, JsonOptions));

        var entry = new AuditEntryEntity
        {
            Id = Guid.NewGuid().ToString("N"),
            TimestampUtc = DateTime.UtcNow.ToString("O"),
            RequestId = requestId,
            Tool = mcpRequest.ToolName,
            Workspace = string.IsNullOrWhiteSpace(mcpRequest.WorkspaceAlias) ? "global" : mcpRequest.WorkspaceAlias,
            Decision = decision,
            Gate = gate,
            ErrorCode = error?.ErrorCode,
            DurationMs = sw.ElapsedMilliseconds,
            Summary = redactedSummary,
            DetailsJson = detailsJson
        };

        try
        {
            await using var db = await dbContextFactory.CreateDbContextAsync(CancellationToken.None).ConfigureAwait(false);
            db.AuditEntries.Add(entry);
            await db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
            await broadcaster.PublishAsync("audit_entry", entry, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to persist audit entry for tool {Tool}", mcpRequest.ToolName);
        }

        return response;
    }
}
