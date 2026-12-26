using System.Diagnostics;
using System.Text.Json;
using Haspra.Core.Common;
using Haspra.Core.Data;
using Haspra.Core.Data.Entities;
using Haspra.Core.Features.Audit;
using Haspra.Core.Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Haspra.Core.Features.Settings;

public sealed record ValidateSdlcBundleQuery(string? Path) : IRequest<Result<SdlcBundleStatusDto>>;

public sealed record UpdateSdlcBundleCommand(string? Path, bool? UseBuiltInSdlcPack = null) : IRequest<Result<SdlcBundleStatusDto>>;

internal static class SdlcBundleInspector
{
    public static async Task<SdlcBundleStatusDto> InspectAsync(string? rawPath, CancellationToken ct)
    {
        var validation = SdlcBundleLayoutResolver.ValidateBundleInput(
            rawPath,
            allowRelativePaths: false);

        if (string.Equals(validation.Status, "SilentSkip", StringComparison.Ordinal))
        {
            return new SdlcBundleStatusDto(
                IsValid: true,
                Status: "SilentSkip",
                ConfiguredPath: null,
                NormalizedStoredPath: null,
                ResolvedRootPath: null,
                DirectoryExists: false,
                HasGuardrailsScript: false,
                HasVerifyGateScript: false,
                HasAgentsDir: false,
                HasRulesDir: false,
                HasSkillsDir: false,
                NodeAvailable: true,
                Warning: null,
                Error: null);
        }

        if (!validation.DirectoryExists)
        {
            return new SdlcBundleStatusDto(
                IsValid: false,
                Status: validation.Status,
                ConfiguredPath: validation.CleanedInput,
                NormalizedStoredPath: null,
                ResolvedRootPath: validation.ResolvedRootPath,
                DirectoryExists: false,
                HasGuardrailsScript: false,
                HasVerifyGateScript: false,
                HasAgentsDir: false,
                HasRulesDir: false,
                HasSkillsDir: false,
                NodeAvailable: false,
                Error: validation.Error);
        }

        var dirs = SdlcBundleLayoutResolver.InspectContextDirectories(validation.CleanedInput);
        var nodeAvailable = await NodeRuntimeProbe.IsNodeAvailableAsync(ct, timeoutSeconds: 3).ConfigureAwait(false);

        if (!validation.IsValid)
        {
            return new SdlcBundleStatusDto(
                IsValid: false,
                Status: validation.Status,
                ConfiguredPath: validation.CleanedInput,
                NormalizedStoredPath: null,
                ResolvedRootPath: validation.ResolvedRootPath,
                DirectoryExists: true,
                HasGuardrailsScript: validation.HasGuardrailsScript,
                HasVerifyGateScript: validation.HasVerifyGateScript,
                HasAgentsDir: dirs.HasAgentsDir,
                HasRulesDir: dirs.HasRulesDir,
                HasSkillsDir: dirs.HasSkillsDir,
                NodeAvailable: nodeAvailable,
                Error: validation.Error);
        }

        if (!nodeAvailable)
        {
            return new SdlcBundleStatusDto(
                IsValid: false,
                Status: "MissingNode",
                ConfiguredPath: validation.CleanedInput,
                NormalizedStoredPath: null,
                ResolvedRootPath: validation.ResolvedRootPath,
                DirectoryExists: true,
                HasGuardrailsScript: true,
                HasVerifyGateScript: validation.HasVerifyGateScript,
                HasAgentsDir: dirs.HasAgentsDir,
                HasRulesDir: dirs.HasRulesDir,
                HasSkillsDir: dirs.HasSkillsDir,
                NodeAvailable: false,
                Error: "SdlcBundlePath is configured, but 'node --version' failed or Node.js runtime was not found in PATH.");
        }

        return new SdlcBundleStatusDto(
            IsValid: true,
            Status: "Linked",
            ConfiguredPath: validation.CleanedInput,
            NormalizedStoredPath: validation.NormalizedStoredPath,
            ResolvedRootPath: validation.ResolvedRootPath,
            DirectoryExists: true,
            HasGuardrailsScript: true,
            HasVerifyGateScript: validation.HasVerifyGateScript,
            HasAgentsDir: dirs.HasAgentsDir,
            HasRulesDir: dirs.HasRulesDir,
            HasSkillsDir: dirs.HasSkillsDir,
            NodeAvailable: true,
            Warning: validation.Warning,
            Error: null);
    }
}

public sealed class ValidateSdlcBundleHandler
    : IRequestHandler<ValidateSdlcBundleQuery, Result<SdlcBundleStatusDto>>
{
    public async Task<Result<SdlcBundleStatusDto>> HandleAsync(
        ValidateSdlcBundleQuery request,
        CancellationToken ct = default)
    {
        var status = await SdlcBundleInspector.InspectAsync(request.Path, ct).ConfigureAwait(false);
        return Result<SdlcBundleStatusDto>.Success(status);
    }
}

public sealed class UpdateSdlcBundleHandler(
    ISdlcBundleConfigStore bundleConfigStore,
    IOptions<HaspraOptions> options,
    IProcessGuardFactory processGuardFactory,
    ISecretProtector secretProtector,
    ISdlcGuardrailBridge guardrailBridge,
    IDbContextFactory<HaspraDbContext> dbContextFactory,
    IOutputRedactor outputRedactor,
    IHaspraEventBroadcaster broadcaster,
    IEmbeddedSdlcPackProvider? embeddedSdlcPack = null)
    : IRequestHandler<UpdateSdlcBundleCommand, Result<SdlcBundleStatusDto>>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<Result<SdlcBundleStatusDto>> HandleAsync(
        UpdateSdlcBundleCommand request,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var nextUseBuiltIn = request.UseBuiltInSdlcPack ?? bundleConfigStore.UseBuiltInSdlcPack;
        SdlcBundleStatusDto inspection;

        if (string.IsNullOrWhiteSpace(request.Path) && nextUseBuiltIn == true && embeddedSdlcPack is not null)
        {
            inspection = new SdlcBundleStatusDto(
                IsValid: true,
                Status: "BuiltIn",
                ConfiguredPath: null,
                NormalizedStoredPath: null,
                ResolvedRootPath: null,
                DirectoryExists: false,
                HasGuardrailsScript: true,
                HasVerifyGateScript: false,
                HasAgentsDir: embeddedSdlcPack.GetAgents().Count > 0,
                HasRulesDir: embeddedSdlcPack.GetRules().Count > 0,
                HasSkillsDir: embeddedSdlcPack.GetSkills().Count > 0,
                NodeAvailable: true,
                Warning: null,
                Error: null,
                UseBuiltInSdlcPack: true);
        }
        else
        {
            inspection = await SdlcBundleInspector.InspectAsync(request.Path, ct).ConfigureAwait(false);
            if (!inspection.IsValid)
            {
                return Result<SdlcBundleStatusDto>.Failure(
                    HaspraErrorCodes.ValidationFailed,
                    gate: 1,
                    message: inspection.Error ?? "Invalid SDLC bundle path.");
            }

            inspection = inspection with { UseBuiltInSdlcPack = nextUseBuiltIn };
        }

        var saveRes = await bundleConfigStore
            .SetPreferenceAsync(inspection.NormalizedStoredPath, nextUseBuiltIn, ct)
            .ConfigureAwait(false);
        if (saveRes.IsFailure)
        {
            return Result<SdlcBundleStatusDto>.Failure(saveRes.Error!);
        }

        sw.Stop();

        var summaryText = inspection.NormalizedStoredPath is not null
            ? $"SDLC bundle updated to '{inspection.NormalizedStoredPath}' ({inspection.Status}) via Admin Dashboard"
            : string.Equals(inspection.Status, "BuiltIn", StringComparison.Ordinal)
                ? "SDLC bundle switched to Built-in Embedded Pack via Admin Dashboard"
                : "SDLC bundle cleared (SilentSkip) via Admin Dashboard";
        var redactedSummary = outputRedactor.Redact(summaryText);
        var detailsDto = new AuditEntryDetailsDto(
            DecisionReason: redactedSummary,
            TouchedFiles: ["config.json"]);
        var detailsJson = outputRedactor.Redact(JsonSerializer.Serialize(detailsDto, JsonOptions));

        var entry = new AuditEntryEntity
        {
            Id = Guid.NewGuid().ToString("N"),
            TimestampUtc = DateTime.UtcNow.ToString("O"),
            RequestId = Guid.NewGuid().ToString("N")[..12],
            Tool = "admin_settings",
            Workspace = "global",
            Decision = "ALLOWED",
            Gate = 5,
            ErrorCode = null,
            DurationMs = sw.ElapsedMilliseconds,
            Summary = redactedSummary,
            DetailsJson = detailsJson
        };

        await using (var db = await dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false))
        {
            db.AuditEntries.Add(entry);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        var auditDto = new AuditEntryDto(
            Id: entry.Id,
            TimestampUtc: entry.TimestampUtc,
            RequestId: entry.RequestId,
            Tool: entry.Tool,
            Workspace: entry.Workspace,
            Decision: entry.Decision,
            Gate: entry.Gate,
            ErrorCode: null,
            DurationMs: entry.DurationMs,
            Summary: entry.Summary,
            Details: detailsDto);

        await broadcaster.PublishAsync("audit_entry", auditDto, ct).ConfigureAwait(false);

        var updatedHost = HostInfoBuilder.Build(
            options.Value,
            processGuardFactory,
            secretProtector,
            guardrailBridge,
            bundleConfigStore,
            embeddedSdlcPack);
        await broadcaster.PublishAsync("host_updated", updatedHost, ct).ConfigureAwait(false);

        return Result<SdlcBundleStatusDto>.Success(inspection);
    }
}
