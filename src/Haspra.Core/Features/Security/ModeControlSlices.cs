using FluentValidation;
using Haspra.Core.Common;
using Haspra.Core.Mediator;

namespace Haspra.Core.Features.Security;

public sealed record SetAutoApproveCommand(string Mode) : IRequest<Result<SystemModeDto>>;

public sealed class SetAutoApproveCommandValidator : AbstractValidator<SetAutoApproveCommand>
{
    public SetAutoApproveCommandValidator()
    {
        RuleFor(x => x.Mode)
            .NotEmpty()
            .Must(m => m is not null && m.Trim().ToLowerInvariant() is "off" or "safe" or "full")
            .WithMessage("Mode must be 'off', 'safe', or 'full'.");
    }
}

public sealed class SetAutoApproveHandler(
    ISystemControlState controlState,
    ILoopBreaker loopBreaker,
    IHaspraEventBroadcaster broadcaster)
    : IRequestHandler<SetAutoApproveCommand, Result<SystemModeDto>>
{
    public async Task<Result<SystemModeDto>> HandleAsync(SetAutoApproveCommand request, CancellationToken ct = default)
    {
        var mode = request.Mode.Trim().ToLowerInvariant();
        controlState.SetAutoApproveMode(mode);
        loopBreaker.ResetOnModeChange();

        var snapshot = loopBreaker.GetSystemModeSnapshot();
        await broadcaster.PublishAsync("mode_changed", snapshot, ct).ConfigureAwait(false);
        return Result<SystemModeDto>.Success(snapshot);
    }
}

public sealed record DismissLoopBreakerCommand() : IRequest<Result<SystemModeDto>>;

public sealed class DismissLoopBreakerHandler(ILoopBreaker loopBreaker)
    : IRequestHandler<DismissLoopBreakerCommand, Result<SystemModeDto>>
{
    public async Task<Result<SystemModeDto>> HandleAsync(DismissLoopBreakerCommand request, CancellationToken ct = default)
    {
        var snapshot = await loopBreaker.DismissAsync(ct).ConfigureAwait(false);
        return Result<SystemModeDto>.Success(snapshot);
    }
}
