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

        var snapshot = new BootstrapStateDto(
            Host: hostInfo,
            Mode: loopBreaker.GetSystemModeSnapshot(),
            PendingApprovals: approvalGateService.GetPendingApprovals(),
            ActiveProcesses: processRegistry.GetActiveProcesses(),
            SessionRules: sessionRuleStore.GetRules(),
            Workspaces: workspaces,
            TokenStatus: tokenStatus,
            HardGuardrails: pathGuard.HardSecretDenylistPatterns,
            AuditLogs: auditLogs);

        return Result<BootstrapStateDto>.Success(snapshot);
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
