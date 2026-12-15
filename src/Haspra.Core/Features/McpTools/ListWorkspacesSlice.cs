using FluentValidation;
using Haspra.Core.Common;
using Haspra.Core.Data;
using Haspra.Core.Mediator;
using Microsoft.EntityFrameworkCore;

namespace Haspra.Core.Features.McpTools;

public sealed record ListWorkspacesQuery() : IRequest<Result<ListWorkspacesOutput>>, IMcpToolRequest
{
    public string ToolName => "list_workspaces";
    public string WorkspaceAlias => string.Empty;
    public IReadOnlyList<string> TargetRelativePaths => [];
}

public sealed record ListWorkspaceItemDto(
    string Alias,
    string Policy,
    string AutoApproveOverride,
    string? CurrentBranch,
    bool IsOnProtectedBranch);

public sealed record ListWorkspacesOutput(IReadOnlyList<ListWorkspaceItemDto> Workspaces);

public sealed class ListWorkspacesQueryValidator : AbstractValidator<ListWorkspacesQuery>
{
}

public sealed class ListWorkspacesHandler(
    IDbContextFactory<HaspraDbContext> dbContextFactory,
    IGitContextService gitContextService)
    : IRequestHandler<ListWorkspacesQuery, Result<ListWorkspacesOutput>>
{
    public async Task<Result<ListWorkspacesOutput>> HandleAsync(ListWorkspacesQuery request, CancellationToken ct = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var workspaces = await db.Workspaces
            .AsNoTracking()
            .Where(w => w.Enabled)
            .OrderBy(w => w.Alias)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var items = new List<ListWorkspaceItemDto>(workspaces.Count);
        foreach (var ws in workspaces)
        {
            var protectedBranches = ws.GetProtectedBranches();
            var gitInfo = await gitContextService
                .GetBranchInfoAsync(ws.RootPath, protectedBranches, ct)
                .ConfigureAwait(false);

            items.Add(new ListWorkspaceItemDto(
                Alias: ws.Alias,
                Policy: ws.Policy,
                AutoApproveOverride: ws.AutoApproveOverride,
                CurrentBranch: gitInfo.CurrentBranch,
                IsOnProtectedBranch: gitInfo.IsOnProtectedBranch));
        }

        return Result<ListWorkspacesOutput>.Success(new ListWorkspacesOutput(items));
    }
}
