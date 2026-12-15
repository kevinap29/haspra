using FluentValidation;
using Haspra.Core.Common;

namespace Haspra.Core.Mediator.Behaviors;

public sealed class ValidationBehavior<TRequest, TResponse>(
    IEnumerable<IValidator<TRequest>> validators)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
    where TResponse : IHaspraResultFactory<TResponse>
{
    public async Task<TResponse> HandleAsync(
        TRequest request,
        RequestHandlerDelegate<TResponse> next,
        CancellationToken ct = default)
    {
        var validatorList = validators.ToList();
        if (validatorList.Count == 0)
        {
            return await next().ConfigureAwait(false);
        }

        var context = new ValidationContext<TRequest>(request);
        var results = await Task.WhenAll(validatorList.Select(v => v.ValidateAsync(context, ct))).ConfigureAwait(false);
        var failures = results
            .SelectMany(r => r.Errors)
            .Where(e => e is not null)
            .ToList();

        if (failures.Count == 0)
        {
            return await next().ConfigureAwait(false);
        }

        var errorMap = failures
            .GroupBy(f => string.IsNullOrWhiteSpace(f.PropertyName) ? "_" : f.PropertyName)
            .ToDictionary(
                g => g.Key,
                g => g.Select(f => f.ErrorMessage).Distinct().ToArray(),
                StringComparer.Ordinal);

        var summaryMessage = string.Join("; ", failures.Select(f => f.ErrorMessage).Distinct());
        var error = new HaspraError(
            HaspraErrorCodes.ValidationFailed,
            Gate: 1,
            Message: summaryMessage,
            Retryable: false,
            ValidationErrors: errorMap);

        return TResponse.CreateFailure(error);
    }
}
