using Haspra.Core.Common;
using Haspra.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace Haspra.Core.Mediator.Behaviors;

public sealed class SecurityGateBehavior<TRequest, TResponse>(
    ISystemControlState controlState,
    IDbContextFactory<HaspraDbContext> dbContextFactory,
    IWorkspacePathGuard pathGuard)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
    where TResponse : IHaspraResultFactory<TResponse>
{
    public async Task<TResponse> HandleAsync(
        TRequest request,
        RequestHandlerDelegate<TResponse> next,
        CancellationToken ct = default)
    {
        if (request is not IMcpToolRequest mcpRequest)
        {
            return await next().ConfigureAwait(false);
        }

        // Gate 1: Pause Switch
        if (controlState.IsPaused)
        {
            return TResponse.CreateFailure(new HaspraError(
                HaspraErrorCodes.HaspraPaused,
                Gate: 1,
                Message: "Haspra is paused by user.",
                Retryable: true));
        }

        // Gate 2: Workspace & Path/Secret Guard (when workspace is targeted)
        if (!string.IsNullOrWhiteSpace(mcpRequest.WorkspaceAlias))
        {
            await using var db = await dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            var workspace = await db.Workspaces
                .AsNoTracking()
                .FirstOrDefaultAsync(w => w.Alias == mcpRequest.WorkspaceAlias, ct)
                .ConfigureAwait(false);

            if (workspace is null)
            {
                return TResponse.CreateFailure(new HaspraError(
                    HaspraErrorCodes.WorkspaceNotFound,
                    Gate: 2,
                    Message: $"Workspace '{mcpRequest.WorkspaceAlias}' is not registered.",
                    Retryable: false));
            }

            if (!workspace.Enabled)
            {
                return TResponse.CreateFailure(new HaspraError(
                    HaspraErrorCodes.WorkspaceDisabled,
                    Gate: 2,
                    Message: $"Workspace '{mcpRequest.WorkspaceAlias}' is disabled.",
                    Retryable: false));
            }

            var rootGuard = pathGuard.ValidateWorkspaceRootPath(workspace.RootPath);
            if (!rootGuard.IsAllowed)
            {
                return TResponse.CreateFailure(rootGuard.Error!);
            }

            foreach (var relPath in mcpRequest.TargetRelativePaths)
            {
                if (string.IsNullOrWhiteSpace(relPath))
                {
                    continue;
                }

                var guard = pathGuard.ResolveAndValidatePath(workspace.RootPath, relPath, allowNonExistentTarget: mcpRequest.AllowNonExistentTargets);
                if (!guard.IsAllowed)
                {
                    return TResponse.CreateFailure(guard.Error!);
                }
            }
        }

        return await next().ConfigureAwait(false);
    }
}
