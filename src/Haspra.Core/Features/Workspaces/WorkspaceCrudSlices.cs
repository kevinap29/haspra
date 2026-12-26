using System.Text.Json;
using System.Text.RegularExpressions;
using FluentValidation;
using Haspra.Core.Common;
using Haspra.Core.Data;
using Haspra.Core.Data.Entities;
using Haspra.Core.Mediator;
using Microsoft.EntityFrameworkCore;

namespace Haspra.Core.Features.Workspaces;

public sealed record GetWorkspacesQuery() : IRequest<Result<IReadOnlyList<WorkspaceDto>>>;

public sealed record CreateWorkspaceCommand(
    string Alias,
    string RootPath,
    bool Enabled = true,
    string Policy = "AskApprove",
    string AutoApproveOverride = "FollowGlobal",
    IReadOnlyList<string>? ProtectedBranches = null) : IRequest<Result<WorkspaceDto>>;

public sealed record UpdateWorkspaceCommand(
    string Alias,
    string RootPath,
    bool Enabled,
    string Policy,
    string AutoApproveOverride,
    IReadOnlyList<string>? ProtectedBranches = null) : IRequest<Result<WorkspaceDto>>;

public sealed record DeleteWorkspaceCommand(string Alias) : IRequest<Result<bool>>;

public sealed partial class CreateWorkspaceCommandValidator : AbstractValidator<CreateWorkspaceCommand>
{
    [GeneratedRegex("^[a-z0-9][a-z0-9-]{1,31}$", RegexOptions.Compiled | RegexOptions.CultureInvariant)]
    private static partial Regex AliasRegex();

    public CreateWorkspaceCommandValidator()
    {
        RuleFor(x => x.Alias)
            .NotEmpty()
            .Matches(AliasRegex())
            .WithMessage("Alias must match ^[a-z0-9][a-z0-9-]{1,31}$.");

        RuleFor(x => x.RootPath)
            .NotEmpty()
            .WithMessage("RootPath is required.");

        RuleFor(x => x.Policy)
            .NotEmpty()
            .Must(p => p is "AskApprove" or "ReadOnly")
            .WithMessage("Policy must be 'AskApprove' or 'ReadOnly'.");

        RuleFor(x => x.AutoApproveOverride)
            .NotEmpty()
            .Must(o => o is "FollowGlobal" or "AlwaysAsk" or "Safe")
            .WithMessage("AutoApproveOverride must be 'FollowGlobal', 'AlwaysAsk', or 'Safe'.");
    }
}

public sealed class UpdateWorkspaceCommandValidator : AbstractValidator<UpdateWorkspaceCommand>
{
    public UpdateWorkspaceCommandValidator()
    {
        RuleFor(x => x.Alias)
            .NotEmpty()
            .WithMessage("Alias is required.");

        RuleFor(x => x.RootPath)
            .NotEmpty()
            .WithMessage("RootPath is required.");

        RuleFor(x => x.Policy)
            .NotEmpty()
            .Must(p => p is "AskApprove" or "ReadOnly")
            .WithMessage("Policy must be 'AskApprove' or 'ReadOnly'.");

        RuleFor(x => x.AutoApproveOverride)
            .NotEmpty()
            .Must(o => o is "FollowGlobal" or "AlwaysAsk" or "Safe")
            .WithMessage("AutoApproveOverride must be 'FollowGlobal', 'AlwaysAsk', or 'Safe'.");
    }
}

public sealed class DeleteWorkspaceCommandValidator : AbstractValidator<DeleteWorkspaceCommand>
{
    public DeleteWorkspaceCommandValidator()
    {
        RuleFor(x => x.Alias)
            .NotEmpty()
            .WithMessage("Alias is required.");
    }
}

internal static class WorkspaceTelemetryMapper
{
    public static async Task<IReadOnlyList<WorkspaceDto>> LoadAllAsync(
        IDbContextFactory<HaspraDbContext> dbContextFactory,
        IGitContextService gitContextService,
        IGitIgnoreMatcher gitIgnoreMatcher,
        CancellationToken ct)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var entities = await db.Workspaces
            .AsNoTracking()
            .OrderBy(w => w.Alias)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var result = new List<WorkspaceDto>(entities.Count);
        foreach (var entity in entities)
        {
            result.Add(await MapSingleAsync(entity, gitContextService, gitIgnoreMatcher, ct).ConfigureAwait(false));
        }

        return result;
    }

    public static async Task<WorkspaceDto> MapSingleAsync(
        WorkspaceEntity entity,
        IGitContextService gitContextService,
        IGitIgnoreMatcher gitIgnoreMatcher,
        CancellationToken ct)
    {
        var protectedBranches = entity.GetProtectedBranches();
        var pathExists = Directory.Exists(entity.RootPath);

        GitBranchInfo gitInfo = new(false, null, false);
        GitIgnoreStats ignoreStats = new(0, 0);

        if (pathExists)
        {
            gitInfo = await gitContextService
                .GetBranchInfoAsync(entity.RootPath, protectedBranches, ct)
                .ConfigureAwait(false);
            ignoreStats = gitIgnoreMatcher.GetStats(entity.RootPath);
        }

        return new WorkspaceDto(
            Alias: entity.Alias,
            RootPath: entity.RootPath,
            Enabled: entity.Enabled,
            Policy: entity.Policy,
            AutoApproveOverride: entity.AutoApproveOverride,
            ProtectedBranches: protectedBranches,
            CurrentBranch: gitInfo.CurrentBranch,
            IsOnProtectedBranch: gitInfo.IsOnProtectedBranch,
            GitignoreFileCount: ignoreStats.FileCount,
            GitignoreRuleCount: ignoreStats.RuleCount,
            PathExists: pathExists);
    }

    public static IReadOnlyList<string> NormalizeProtectedBranches(IReadOnlyList<string>? branches)
    {
        if (branches is null)
        {
            return WorkspaceSeedOptions.DefaultProtectedBranches;
        }

        return HaspraOptions.NormalizeDistinctStrings(branches);
    }
}

public sealed class GetWorkspacesHandler(
    IDbContextFactory<HaspraDbContext> dbContextFactory,
    IGitContextService gitContextService,
    IGitIgnoreMatcher gitIgnoreMatcher)
    : IRequestHandler<GetWorkspacesQuery, Result<IReadOnlyList<WorkspaceDto>>>
{
    public async Task<Result<IReadOnlyList<WorkspaceDto>>> HandleAsync(
        GetWorkspacesQuery request,
        CancellationToken ct = default)
    {
        var list = await WorkspaceTelemetryMapper
            .LoadAllAsync(dbContextFactory, gitContextService, gitIgnoreMatcher, ct)
            .ConfigureAwait(false);
        return Result<IReadOnlyList<WorkspaceDto>>.Success(list);
    }
}

public sealed class CreateWorkspaceHandler(
    IDbContextFactory<HaspraDbContext> dbContextFactory,
    IWorkspacePathGuard pathGuard,
    IGitContextService gitContextService,
    IGitIgnoreMatcher gitIgnoreMatcher,
    IHaspraEventBroadcaster broadcaster)
    : IRequestHandler<CreateWorkspaceCommand, Result<WorkspaceDto>>
{
    public async Task<Result<WorkspaceDto>> HandleAsync(
        CreateWorkspaceCommand request,
        CancellationToken ct = default)
    {
        var alias = request.Alias.Trim().ToLowerInvariant();
        var rootPath = request.RootPath.Trim();

        var guard = pathGuard.ValidateWorkspaceRootPath(rootPath);
        if (!guard.IsAllowed)
        {
            return Result<WorkspaceDto>.Failure(guard.Error!);
        }

        var canonicalPath = guard.ResolvedFullPath ?? Path.GetFullPath(rootPath);
        if (!Directory.Exists(canonicalPath))
        {
            return Result<WorkspaceDto>.Failure(
                HaspraErrorCodes.PathNotFound,
                gate: 2,
                message: $"Workspace directory does not exist on disk: '{rootPath}'.");
        }

        var protectedBranches = WorkspaceTelemetryMapper.NormalizeProtectedBranches(request.ProtectedBranches);
        var nowUtc = DateTime.UtcNow.ToString("O");

        await using var db = await dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var exists = await db.Workspaces
            .AsNoTracking()
            .AnyAsync(w => w.Alias == alias, ct)
            .ConfigureAwait(false);
        if (exists)
        {
            return Result<WorkspaceDto>.Failure(
                HaspraErrorCodes.WorkspaceAlreadyExists,
                gate: 1,
                message: $"Workspace alias '{alias}' already exists.");
        }

        var entity = new WorkspaceEntity
        {
            Alias = alias,
            RootPath = canonicalPath,
            Enabled = request.Enabled,
            Policy = request.Policy,
            AutoApproveOverride = request.AutoApproveOverride,
            ProtectedBranchesJson = JsonSerializer.Serialize(protectedBranches),
            CreatedUtc = nowUtc,
            UpdatedUtc = nowUtc
        };

        db.Workspaces.Add(entity);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        gitIgnoreMatcher.InvalidateCache(canonicalPath);

        var allWorkspaces = await WorkspaceTelemetryMapper
            .LoadAllAsync(dbContextFactory, gitContextService, gitIgnoreMatcher, ct)
            .ConfigureAwait(false);
        await broadcaster.PublishAsync("workspaces_updated", allWorkspaces, ct).ConfigureAwait(false);

        var created = allWorkspaces.First(w => string.Equals(w.Alias, alias, StringComparison.Ordinal));
        return Result<WorkspaceDto>.Success(created);
    }
}

public sealed class UpdateWorkspaceHandler(
    IDbContextFactory<HaspraDbContext> dbContextFactory,
    IWorkspacePathGuard pathGuard,
    IGitContextService gitContextService,
    IGitIgnoreMatcher gitIgnoreMatcher,
    ISessionRuleStore sessionRuleStore,
    IHaspraEventBroadcaster broadcaster)
    : IRequestHandler<UpdateWorkspaceCommand, Result<WorkspaceDto>>
{
    public async Task<Result<WorkspaceDto>> HandleAsync(
        UpdateWorkspaceCommand request,
        CancellationToken ct = default)
    {
        var alias = request.Alias.Trim().ToLowerInvariant();
        var rootPath = request.RootPath.Trim();

        var guard = pathGuard.ValidateWorkspaceRootPath(rootPath);
        if (!guard.IsAllowed)
        {
            return Result<WorkspaceDto>.Failure(guard.Error!);
        }

        var canonicalPath = guard.ResolvedFullPath ?? Path.GetFullPath(rootPath);
        if (!Directory.Exists(canonicalPath))
        {
            return Result<WorkspaceDto>.Failure(
                HaspraErrorCodes.PathNotFound,
                gate: 2,
                message: $"Workspace directory does not exist on disk: '{rootPath}'.");
        }

        var protectedBranches = WorkspaceTelemetryMapper.NormalizeProtectedBranches(request.ProtectedBranches);

        await using var db = await dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var entity = await db.Workspaces
            .FirstOrDefaultAsync(w => w.Alias == alias, ct)
            .ConfigureAwait(false);

        if (entity is null)
        {
            return Result<WorkspaceDto>.Failure(
                HaspraErrorCodes.WorkspaceNotFound,
                gate: 2,
                message: $"Workspace '{alias}' was not found.");
        }

        var oldPath = entity.RootPath;
        var oldEnabled = entity.Enabled;
        var oldPolicy = entity.Policy;
        var oldOverride = entity.AutoApproveOverride;
        entity.RootPath = canonicalPath;
        entity.Enabled = request.Enabled;
        entity.Policy = request.Policy;
        entity.AutoApproveOverride = request.AutoApproveOverride;
        entity.ProtectedBranchesJson = JsonSerializer.Serialize(protectedBranches);
        entity.UpdatedUtc = DateTime.UtcNow.ToString("O");

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        gitIgnoreMatcher.InvalidateCache(oldPath);
        gitIgnoreMatcher.InvalidateCache(canonicalPath);

        var pathComparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        var rootPathChanged = !string.Equals(Path.GetFullPath(oldPath), canonicalPath, pathComparison);
        var becameDisabled = oldEnabled && !request.Enabled;
        var becameReadOnly = !string.Equals(oldPolicy, "ReadOnly", StringComparison.OrdinalIgnoreCase) &&
                             string.Equals(request.Policy, "ReadOnly", StringComparison.OrdinalIgnoreCase);
        var becameAlwaysAsk = !string.Equals(oldOverride, "AlwaysAsk", StringComparison.OrdinalIgnoreCase) &&
                              string.Equals(request.AutoApproveOverride, "AlwaysAsk", StringComparison.OrdinalIgnoreCase);
        if (rootPathChanged || becameDisabled || becameReadOnly || becameAlwaysAsk)
        {
            await sessionRuleStore.RemoveRulesForWorkspaceAsync(alias, ct).ConfigureAwait(false);
        }

        var allWorkspaces = await WorkspaceTelemetryMapper
            .LoadAllAsync(dbContextFactory, gitContextService, gitIgnoreMatcher, ct)
            .ConfigureAwait(false);
        await broadcaster.PublishAsync("workspaces_updated", allWorkspaces, ct).ConfigureAwait(false);

        var updated = allWorkspaces.First(w => string.Equals(w.Alias, alias, StringComparison.Ordinal));
        return Result<WorkspaceDto>.Success(updated);
    }
}

public sealed class DeleteWorkspaceHandler(
    IDbContextFactory<HaspraDbContext> dbContextFactory,
    IGitContextService gitContextService,
    IGitIgnoreMatcher gitIgnoreMatcher,
    ISessionRuleStore sessionRuleStore,
    IHaspraEventBroadcaster broadcaster)
    : IRequestHandler<DeleteWorkspaceCommand, Result<bool>>
{
    public async Task<Result<bool>> HandleAsync(
        DeleteWorkspaceCommand request,
        CancellationToken ct = default)
    {
        var alias = request.Alias.Trim().ToLowerInvariant();
        await using var db = await dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var entity = await db.Workspaces
            .FirstOrDefaultAsync(w => w.Alias == alias, ct)
            .ConfigureAwait(false);

        if (entity is null)
        {
            return Result<bool>.Failure(
                HaspraErrorCodes.WorkspaceNotFound,
                gate: 2,
                message: $"Workspace '{alias}' was not found.");
        }

        var oldPath = entity.RootPath;
        db.Workspaces.Remove(entity);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        gitIgnoreMatcher.InvalidateCache(oldPath);
        await sessionRuleStore.RemoveRulesForWorkspaceAsync(alias, ct).ConfigureAwait(false);

        var allWorkspaces = await WorkspaceTelemetryMapper
            .LoadAllAsync(dbContextFactory, gitContextService, gitIgnoreMatcher, ct)
            .ConfigureAwait(false);
        await broadcaster.PublishAsync("workspaces_updated", allWorkspaces, ct).ConfigureAwait(false);

        return Result<bool>.Success(true);
    }
}
