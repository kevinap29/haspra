using FluentValidation;
using Haspra.Core.Common;
using Haspra.Core.Mediator;

namespace Haspra.Core.Features.Processes;

public sealed record GetActiveProcessesQuery() : IRequest<Result<IReadOnlyList<ActiveProcessDto>>>;

public sealed record KillProcessCommand(int Pid) : IRequest<Result<ActiveProcessDto>>;

public sealed class KillProcessCommandValidator : AbstractValidator<KillProcessCommand>
{
    public KillProcessCommandValidator()
    {
        RuleFor(x => x.Pid)
            .GreaterThan(0)
            .WithMessage("Pid must be a positive integer.");
    }
}

public sealed class GetActiveProcessesHandler(IActiveProcessRegistry registry)
    : IRequestHandler<GetActiveProcessesQuery, Result<IReadOnlyList<ActiveProcessDto>>>
{
    public Task<Result<IReadOnlyList<ActiveProcessDto>>> HandleAsync(
        GetActiveProcessesQuery request,
        CancellationToken ct = default) =>
        Task.FromResult(Result<IReadOnlyList<ActiveProcessDto>>.Success(registry.GetActiveProcesses()));
}

public sealed class KillProcessHandler(IActiveProcessRegistry registry)
    : IRequestHandler<KillProcessCommand, Result<ActiveProcessDto>>
{
    public Task<Result<ActiveProcessDto>> HandleAsync(
        KillProcessCommand request,
        CancellationToken ct = default) =>
        registry.KillProcessAsync(request.Pid, ct);
}
