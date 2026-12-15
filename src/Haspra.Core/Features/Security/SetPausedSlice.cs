using Haspra.Core.Common;
using Haspra.Core.Mediator;

namespace Haspra.Core.Features.Security;

public sealed record SetPausedCommand(bool Paused) : IRequest<Result<SetPausedOutput>>;

public sealed record SetPausedOutput(bool IsPaused);

public sealed class SetPausedHandler(ISystemControlState controlState)
    : IRequestHandler<SetPausedCommand, Result<SetPausedOutput>>
{
    public Task<Result<SetPausedOutput>> HandleAsync(SetPausedCommand request, CancellationToken ct = default)
    {
        controlState.SetPaused(request.Paused);
        return Task.FromResult(Result<SetPausedOutput>.Success(new SetPausedOutput(controlState.IsPaused)));
    }
}
