using FluentValidation;
using Haspra.Core.Common;
using Haspra.Core.Mediator;

namespace Haspra.Core.Features.Approvals;

public sealed record ResolveApprovalCommand(
    string ApprovalId,
    string Decision,
    string? SessionScope = null,
    string? Reason = null) : IRequest<Result<ApprovalResolveResponse>>;

public sealed class ResolveApprovalCommandValidator : AbstractValidator<ResolveApprovalCommand>
{
    public ResolveApprovalCommandValidator()
    {
        RuleFor(x => x.ApprovalId)
            .NotEmpty()
            .WithMessage("ApprovalId is required.");

        RuleFor(x => x.Decision)
            .NotEmpty()
            .Must(d => d is not null && d.Trim().ToLowerInvariant() is "once" or "session" or "reject")
            .WithMessage("Decision must be 'once', 'session', or 'reject'.");
    }
}

public sealed class ResolveApprovalHandler(IApprovalGateService approvalGateService)
    : IRequestHandler<ResolveApprovalCommand, Result<ApprovalResolveResponse>>
{
    public Task<Result<ApprovalResolveResponse>> HandleAsync(
        ResolveApprovalCommand request,
        CancellationToken ct = default) =>
        approvalGateService.ResolveAsync(
            request.ApprovalId,
            request.Decision,
            request.SessionScope,
            request.Reason,
            ct);
}
