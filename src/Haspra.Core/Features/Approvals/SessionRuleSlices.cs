using FluentValidation;
using Haspra.Core.Common;
using Haspra.Core.Mediator;

namespace Haspra.Core.Features.Approvals;

public sealed record GetSessionRulesQuery() : IRequest<Result<IReadOnlyList<SessionRuleDto>>>;

public sealed record DeleteSessionRuleCommand(string Id) : IRequest<Result<bool>>;

public sealed record ClearSessionRulesCommand() : IRequest<Result<bool>>;

public sealed class DeleteSessionRuleCommandValidator : AbstractValidator<DeleteSessionRuleCommand>
{
    public DeleteSessionRuleCommandValidator()
    {
        RuleFor(x => x.Id)
            .NotEmpty()
            .WithMessage("Session rule id is required.");
    }
}

public sealed class GetSessionRulesHandler(ISessionRuleStore sessionRuleStore)
    : IRequestHandler<GetSessionRulesQuery, Result<IReadOnlyList<SessionRuleDto>>>
{
    public Task<Result<IReadOnlyList<SessionRuleDto>>> HandleAsync(
        GetSessionRulesQuery request,
        CancellationToken ct = default) =>
        Task.FromResult(Result<IReadOnlyList<SessionRuleDto>>.Success(sessionRuleStore.GetRules()));
}

public sealed class DeleteSessionRuleHandler(ISessionRuleStore sessionRuleStore)
    : IRequestHandler<DeleteSessionRuleCommand, Result<bool>>
{
    public async Task<Result<bool>> HandleAsync(
        DeleteSessionRuleCommand request,
        CancellationToken ct = default)
    {
        var removed = await sessionRuleStore.RemoveRuleAsync(request.Id.Trim(), ct).ConfigureAwait(false);
        if (!removed)
        {
            return Result<bool>.Failure(
                HaspraErrorCodes.SessionRuleNotFound,
                gate: 3,
                message: $"Session rule '{request.Id}' was not found.");
        }

        return Result<bool>.Success(true);
    }
}

public sealed class ClearSessionRulesHandler(ISessionRuleStore sessionRuleStore)
    : IRequestHandler<ClearSessionRulesCommand, Result<bool>>
{
    public async Task<Result<bool>> HandleAsync(
        ClearSessionRulesCommand request,
        CancellationToken ct = default)
    {
        await sessionRuleStore.ClearAllAsync(ct).ConfigureAwait(false);
        return Result<bool>.Success(true);
    }
}
