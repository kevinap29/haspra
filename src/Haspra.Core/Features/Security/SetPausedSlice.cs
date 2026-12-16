using Haspra.Core.Common;
using Haspra.Core.Mediator;

namespace Haspra.Core.Features.Security;

public sealed record SetPausedCommand(bool Paused) : IRequest<Result<SetPausedOutput>>;

public sealed record SetPausedOutput(bool IsPaused);

public sealed class SetPausedHandler(
    ISystemControlState controlState,
    ILoopBreaker loopBreaker,
    IApprovalGateService approvalGateService,
    IHaspraEventBroadcaster broadcaster)
    : IRequestHandler<SetPausedCommand, Result<SetPausedOutput>>
{
    public async Task<Result<SetPausedOutput>> HandleAsync(SetPausedCommand request, CancellationToken ct = default)
    {
        controlState.SetPaused(request.Paused);
        if (request.Paused)
        {
            await approvalGateService.RejectAllPendingAsync("Haspra paused by user.", ct).ConfigureAwait(false);
        }

        await broadcaster.PublishAsync("mode_changed", loopBreaker.GetSystemModeSnapshot(), ct).ConfigureAwait(false);
        return Result<SetPausedOutput>.Success(new SetPausedOutput(controlState.IsPaused));
    }
}
