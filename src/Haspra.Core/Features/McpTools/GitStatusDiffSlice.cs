using FluentValidation;
using Haspra.Core.Common;
using Haspra.Core.Data;
using Haspra.Core.Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Haspra.Core.Features.McpTools;

public sealed record GitStatusDiffQuery(
    string Workspace,
    string Mode = "status",
    string? Path = null)
    : IRequest<Result<GitStatusDiffOutput>>, IMcpToolRequest
{
    public string ToolName => "git_status_diff";
    public string WorkspaceAlias => Workspace;
    public IReadOnlyList<string> TargetRelativePaths =>
        string.IsNullOrWhiteSpace(Path) ? [] : [Path];
}

public sealed record GitStatusDiffOutput(
    string? Branch,
    bool IsOnProtectedBranch,
    string Output,
    bool Truncated,
    string? SpillId = null,
    int? TotalLines = null,
    int? TotalBytes = null,
    string? Hint = null);

public sealed class GitStatusDiffQueryValidator : AbstractValidator<GitStatusDiffQuery>
{
    private static readonly HashSet<string> ValidModes = new(StringComparer.OrdinalIgnoreCase)
    {
        "status", "diff_unstaged", "diff_staged", "diff_stat"
    };

    public GitStatusDiffQueryValidator()
    {
        RuleFor(x => x.Workspace).NotEmpty().WithMessage("Workspace alias is required.");
        RuleFor(x => x.Mode)
            .Must(m => string.IsNullOrWhiteSpace(m) || ValidModes.Contains(m))
            .WithMessage("Mode must be 'status', 'diff_unstaged', 'diff_staged', or 'diff_stat'.");
    }
}

public sealed class GitStatusDiffHandler(
    IDbContextFactory<HaspraDbContext> dbContextFactory,
    IWorkspacePathGuard pathGuard,
    IGitContextService gitContextService,
    ISpillCacheStore spillCacheStore,
    IOutputRedactor outputRedactor,
    IHaspraRequestContext? requestContext = null,
    IOptions<HaspraOptions>? options = null)
    : IRequestHandler<GitStatusDiffQuery, Result<GitStatusDiffOutput>>
{
    public async Task<Result<GitStatusDiffOutput>> HandleAsync(GitStatusDiffQuery request, CancellationToken ct = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var ws = await db.Workspaces.AsNoTracking().FirstOrDefaultAsync(w => w.Alias == request.Workspace, ct).ConfigureAwait(false);
        if (ws is null)
        {
            return Result<GitStatusDiffOutput>.Failure(HaspraErrorCodes.WorkspaceNotFound, 2, $"Workspace '{request.Workspace}' not found.");
        }

        string? normalizedPath = null;
        if (!string.IsNullOrWhiteSpace(request.Path))
        {
            var guard = pathGuard.ResolveAndValidatePath(ws.RootPath, request.Path, allowNonExistentTarget: true);
            if (!guard.IsAllowed)
            {
                return Result<GitStatusDiffOutput>.Failure(guard.Error!);
            }
            normalizedPath = guard.NormalizedRelativePath;
        }

        var mode = string.IsNullOrWhiteSpace(request.Mode) ? "status" : request.Mode.ToLowerInvariant();
        var gitRes = await gitContextService
            .ExecuteReadOnlyAsync(ws.RootPath, mode, normalizedPath, ws.GetProtectedBranches(), ct)
            .ConfigureAwait(false);

        if (gitRes.IsFailure)
        {
            return Result<GitStatusDiffOutput>.Failure(gitRes.Error!);
        }

        var redacted = outputRedactor.Redact(gitRes.Value!.Output);
        var budget = await spillCacheStore.ApplyBudgetAsync(redacted, ct).ConfigureAwait(false);

        if (requestContext is not null)
        {
            requestContext.AuditRawBytes = budget.TotalBytes;
            requestContext.AuditOutputBytes = System.Text.Encoding.UTF8.GetByteCount(budget.InlineText);
            requestContext.AuditOutputCapBytes = options?.Value.SpillCache.MaxInlineBytes ?? 8800;
            requestContext.AuditSpillId = budget.Truncated ? budget.SpillId : null;
        }

        return Result<GitStatusDiffOutput>.Success(new GitStatusDiffOutput(
            Branch: gitRes.Value.Branch,
            IsOnProtectedBranch: gitRes.Value.IsOnProtectedBranch,
            Output: budget.InlineText,
            Truncated: budget.Truncated,
            SpillId: budget.Truncated ? budget.SpillId : null,
            TotalLines: budget.Truncated ? budget.TotalLines : null,
            TotalBytes: budget.Truncated ? budget.TotalBytes : null,
            Hint: budget.Truncated ? "Use read_slices with spillId + startLine/endLine" : null));
    }
}
