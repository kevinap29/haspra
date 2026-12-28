using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Haspra.Core.Common;
using Haspra.Core.Data;
using Haspra.Core.Data.Entities;
using Haspra.Core.Features.Workspaces;
using Haspra.Core.Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Haspra.Core.Features.Audit;

public sealed record GetBootstrapStateQuery() : IRequest<Result<BootstrapStateDto>>;

public sealed record GetTokenSavingsTelemetryQuery(int Days = 30) : IRequest<Result<TokenSavingsSummaryDto>>;

public sealed record GetAuditLogsQuery(
    int? Limit = 200,
    string? Decision = null,
    string? Workspace = null,
    string? Q = null) : IRequest<Result<IReadOnlyList<AuditEntryDto>>>;

public sealed record ExportAuditJsonlCommand(Stream OutputStream) : IRequest<Result<int>>;

internal static class AuditEntryMapper
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static AuditEntryDto ToDto(AuditEntryEntity entity, IOutputRedactor redactor)
    {
        AuditEntryDetailsDto? details = null;
        if (!string.IsNullOrWhiteSpace(entity.DetailsJson))
        {
            try
            {
                details = JsonSerializer.Deserialize<AuditEntryDetailsDto>(entity.DetailsJson, JsonOptions);
            }
            catch
            {
                details = null;
            }
        }

        details ??= new AuditEntryDetailsDto(DecisionReason: redactor.Redact(entity.Summary));

        return new AuditEntryDto(
            Id: entity.Id,
            TimestampUtc: entity.TimestampUtc,
            RequestId: entity.RequestId,
            Tool: entity.Tool,
            Workspace: entity.Workspace,
            Decision: entity.Decision,
            Gate: entity.Gate,
            ErrorCode: entity.ErrorCode,
            DurationMs: entity.DurationMs,
            Summary: redactor.Redact(entity.Summary),
            Details: details);
    }
}

internal static class HostInfoBuilder
{
    public static HostInfoDto Build(
        HaspraOptions opts,
        IProcessGuardFactory processGuardFactory,
        ISecretProtector secretProtector,
        ISdlcGuardrailBridge guardrailBridge,
        ISdlcBundleConfigStore bundleConfigStore,
        IEmbeddedSdlcPackProvider? embeddedSdlcPack = null)
    {
        var osRid = OperatingSystem.IsWindows()
            ? "win-x64"
            : OperatingSystem.IsMacOS()
                ? (RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "osx-arm64" : "osx-x64")
                : "linux-x64";

        var currentBundlePath = bundleConfigStore.CurrentPath;
        return new HostInfoDto(
            Version: HaspraVersion.DisplayVersion,
            OsRid: osRid,
            McpPort: opts.McpPort,
            AdminPort: opts.AdminPort,
            McpPublicUrl: opts.PublicMcpUrl,
            AllowedHosts: HaspraOptions.NormalizeDistinctStrings(opts.AllowedHosts),
            ProcessGuardKind: processGuardFactory.GuardKind,
            TokenStorageKind: secretProtector.StorageKind,
            SdlcGuardrailStatus: guardrailBridge.GuardrailStatus,
            SdlcBundlePath: string.IsNullOrWhiteSpace(currentBundlePath) ? null : currentBundlePath,
            UseBuiltInSdlcPack: bundleConfigStore.UseBuiltInSdlcPack,
            BuiltInSdlcPackAvailable: embeddedSdlcPack is not null);
    }
}

public sealed class GetBootstrapStateHandler(
    IOptions<HaspraOptions> options,
    IProcessGuardFactory processGuardFactory,
    ISecretProtector secretProtector,
    ISdlcGuardrailBridge guardrailBridge,
    ISdlcBundleConfigStore bundleConfigStore,
    ILoopBreaker loopBreaker,
    IApprovalGateService approvalGateService,
    IActiveProcessRegistry processRegistry,
    ISessionRuleStore sessionRuleStore,
    IBearerTokenAuthService authService,
    IWorkspacePathGuard pathGuard,
    IGitContextService gitContextService,
    IGitIgnoreMatcher gitIgnoreMatcher,
    IDbContextFactory<HaspraDbContext> dbContextFactory,
    IOutputRedactor outputRedactor,
    IEmbeddedSdlcPackProvider? embeddedSdlcPack = null)
    : IRequestHandler<GetBootstrapStateQuery, Result<BootstrapStateDto>>
{
    private const int BootstrapMaxAuditLogs = 200;

    public async Task<Result<BootstrapStateDto>> HandleAsync(
        GetBootstrapStateQuery request,
        CancellationToken ct = default)
    {
        var opts = options.Value;
        var hostInfo = HostInfoBuilder.Build(
            opts,
            processGuardFactory,
            secretProtector,
            guardrailBridge,
            bundleConfigStore,
            embeddedSdlcPack);

        var workspaces = await WorkspaceTelemetryMapper
            .LoadAllAsync(dbContextFactory, gitContextService, gitIgnoreMatcher, ct)
            .ConfigureAwait(false);

        var tokenStatus = await authService.GetStatusAsync(ct).ConfigureAwait(false);

        await using var db = await dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var rawLogs = await db.AuditEntries
            .AsNoTracking()
            .OrderByDescending(a => a.TimestampUtc)
            .Take(BootstrapMaxAuditLogs)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var auditLogs = rawLogs.Select(e => AuditEntryMapper.ToDto(e, outputRedactor)).ToList();
        var telemetry = await TokenSavingsAggregator.ComputeAsync(db, windowDays: 30, ct).ConfigureAwait(false);

        var snapshot = new BootstrapStateDto(
            Host: hostInfo,
            Mode: loopBreaker.GetSystemModeSnapshot(),
            PendingApprovals: approvalGateService.GetPendingApprovals(),
            ActiveProcesses: processRegistry.GetActiveProcesses(),
            SessionRules: sessionRuleStore.GetRules(),
            Workspaces: workspaces,
            TokenStatus: tokenStatus,
            HardGuardrails: pathGuard.HardSecretDenylistPatterns,
            AuditLogs: auditLogs,
            Telemetry: telemetry);

        return Result<BootstrapStateDto>.Success(snapshot);
    }
}

internal static class TokenSavingsAggregator
{
    public static async Task<TokenSavingsSummaryDto> ComputeAsync(
        HaspraDbContext db,
        int windowDays,
        CancellationToken ct)
    {
        var days = Math.Clamp(windowDays, 1, 365);
        var cutoffIso = DateTime.UtcNow.AddDays(-days).ToString("O");

        var rows = await db.AuditEntries
            .AsNoTracking()
            .Where(a => string.Compare(a.TimestampUtc, cutoffIso) >= 0)
            .Select(a => new { a.Tool, a.RawBytes, a.ReturnedBytes, a.DetailsJson })
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var totalCalls = rows.Count;
        var budgetedCalls = 0;
        var totalSpills = 0;
        long totalRaw = 0;
        long totalReturned = 0;
        long grossSavedBytes = 0;
        long spillReadBytes = 0;
        var spillReadCalls = 0;

        var byTool = new Dictionary<string, (int Calls, long Raw, long Returned, int Spills)>(StringComparer.OrdinalIgnoreCase);

        foreach (var r in rows)
        {
            var ret = Math.Max(0L, r.ReturnedBytes);
            var detailsJson = r.DetailsJson ?? string.Empty;
            var isSpillRead =
                detailsJson.Contains("\"isSpillRead\":true", StringComparison.Ordinal) ||
                (string.Equals(r.Tool, "read_slices", StringComparison.OrdinalIgnoreCase) &&
                 detailsJson.Contains("\"spill:sp_", StringComparison.Ordinal));

            if (isSpillRead)
            {
                spillReadCalls++;
                if (ret > 0)
                {
                    budgetedCalls++;
                    spillReadBytes += ret;
                    totalReturned += ret;
                }

                byTool.TryGetValue(r.Tool, out var curSpillRead);
                byTool[r.Tool] = (curSpillRead.Calls + 1, curSpillRead.Raw, curSpillRead.Returned + ret, curSpillRead.Spills);
                continue;
            }

            var raw = Math.Max(0L, r.RawBytes);
            if (raw < ret) raw = ret;

            var hasSpill = !string.IsNullOrEmpty(detailsJson) &&
                           detailsJson.Contains("\"spillId\":\"sp_", StringComparison.Ordinal);

            if (raw > 0 || ret > 0)
            {
                budgetedCalls++;
                totalRaw += raw;
                totalReturned += ret;
                grossSavedBytes += raw - ret;
            }

            if (hasSpill)
            {
                totalSpills++;
            }

            if (raw > 0 || ret > 0 || hasSpill)
            {
                byTool.TryGetValue(r.Tool, out var cur);
                byTool[r.Tool] = (cur.Calls + 1, cur.Raw + raw, cur.Returned + ret, cur.Spills + (hasSpill ? 1 : 0));
            }
        }

        var savedBytes = Math.Max(0L, grossSavedBytes - spillReadBytes);
        var savingsPercent = totalRaw > 0 ? Math.Round(savedBytes * 100.0 / totalRaw, 1) : 0.0;
        var estTokensSaved = savedBytes / 4L;

        var breakdown = byTool
            .Select(kvp =>
            {
                var saved = Math.Max(0L, kvp.Value.Raw - kvp.Value.Returned);
                return new TokenSavingsToolBreakdownDto(
                    Tool: kvp.Key,
                    Calls: kvp.Value.Calls,
                    RawBytes: kvp.Value.Raw,
                    ReturnedBytes: kvp.Value.Returned,
                    SavedBytes: saved,
                    EstimatedTokensSaved: saved / 4L,
                    SpillCount: kvp.Value.Spills);
            })
            .OrderByDescending(x => x.SavedBytes)
            .ThenByDescending(x => x.Calls)
            .Take(8)
            .ToList();

        return new TokenSavingsSummaryDto(
            WindowDays: days,
            TotalCalls: totalCalls,
            BudgetedCalls: budgetedCalls,
            SpillCount: totalSpills,
            TotalRawBytes: totalRaw,
            TotalReturnedBytes: totalReturned,
            SavedBytes: savedBytes,
            SavingsPercent: savingsPercent,
            EstimatedTokensSaved: estTokensSaved,
            ByTool: breakdown,
            GrossSavedBytes: grossSavedBytes,
            SpillReadBytes: spillReadBytes,
            SpillReadCalls: spillReadCalls);
    }
}

public sealed class GetTokenSavingsTelemetryHandler(
    IDbContextFactory<HaspraDbContext> dbContextFactory)
    : IRequestHandler<GetTokenSavingsTelemetryQuery, Result<TokenSavingsSummaryDto>>
{
    public async Task<Result<TokenSavingsSummaryDto>> HandleAsync(
        GetTokenSavingsTelemetryQuery request,
        CancellationToken ct = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var summary = await TokenSavingsAggregator.ComputeAsync(db, request.Days, ct).ConfigureAwait(false);
        return Result<TokenSavingsSummaryDto>.Success(summary);
    }
}

public sealed class GetAuditLogsHandler(
    IDbContextFactory<HaspraDbContext> dbContextFactory,
    IOutputRedactor outputRedactor)
    : IRequestHandler<GetAuditLogsQuery, Result<IReadOnlyList<AuditEntryDto>>>
{
    public async Task<Result<IReadOnlyList<AuditEntryDto>>> HandleAsync(
        GetAuditLogsQuery request,
        CancellationToken ct = default)
    {
        var limit = Math.Clamp(request.Limit ?? 200, 1, 2000);
        var decisionFilter = string.IsNullOrWhiteSpace(request.Decision) ? null : request.Decision.Trim().ToUpperInvariant();
        var workspaceFilter = string.IsNullOrWhiteSpace(request.Workspace) ? null : request.Workspace.Trim().ToLowerInvariant();
        var searchQuery = string.IsNullOrWhiteSpace(request.Q) ? null : request.Q.Trim();

        await using var db = await dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        IQueryable<AuditEntryEntity> query = db.AuditEntries.AsNoTracking();

        if (decisionFilter is not null && !string.Equals(decisionFilter, "ALL", StringComparison.Ordinal))
        {
            query = query.Where(a => a.Decision == decisionFilter);
        }

        if (workspaceFilter is not null && !string.Equals(workspaceFilter, "all", StringComparison.Ordinal))
        {
            query = query.Where(a => a.Workspace.ToLower() == workspaceFilter);
        }

        if (searchQuery is not null)
        {
            var lowered = searchQuery.ToLowerInvariant();
            query = query.Where(a =>
                a.Tool.ToLower().Contains(lowered) ||
                a.Workspace.ToLower().Contains(lowered) ||
                a.Summary.ToLower().Contains(lowered) ||
                (a.ErrorCode != null && a.ErrorCode.ToLower().Contains(lowered)) ||
                a.DetailsJson.ToLower().Contains(lowered));
        }

        var rows = await query
            .OrderByDescending(a => a.TimestampUtc)
            .Take(limit)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var dtos = rows.Select(e => AuditEntryMapper.ToDto(e, outputRedactor)).ToList();
        return Result<IReadOnlyList<AuditEntryDto>>.Success(dtos);
    }
}

public sealed class ExportAuditJsonlHandler(
    IDbContextFactory<HaspraDbContext> dbContextFactory,
    IOutputRedactor outputRedactor)
    : IRequestHandler<ExportAuditJsonlCommand, Result<int>>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<Result<int>> HandleAsync(
        ExportAuditJsonlCommand request,
        CancellationToken ct = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var count = 0;

        await using var writer = new StreamWriter(
            request.OutputStream,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            bufferSize: 8192,
            leaveOpen: true);

        await foreach (var entity in db.AuditEntries
            .AsNoTracking()
            .OrderByDescending(a => a.TimestampUtc)
            .AsAsyncEnumerable()
            .WithCancellation(ct)
            .ConfigureAwait(false))
        {
            var dto = AuditEntryMapper.ToDto(entity, outputRedactor);
            var line = outputRedactor.Redact(JsonSerializer.Serialize(dto, JsonOptions));
            await writer.WriteLineAsync(line.AsMemory(), ct).ConfigureAwait(false);
            count++;
        }

        await writer.FlushAsync(ct).ConfigureAwait(false);
        return Result<int>.Success(count);
    }
}
