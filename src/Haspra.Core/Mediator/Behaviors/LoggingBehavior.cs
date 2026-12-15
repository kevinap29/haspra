using System.Diagnostics;
using Haspra.Core.Common;
using Microsoft.Extensions.Logging;

namespace Haspra.Core.Mediator.Behaviors;

public sealed class LoggingBehavior<TRequest, TResponse>(
    IHaspraRequestContext requestContext,
    ILogger<LoggingBehavior<TRequest, TResponse>> logger)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    public async Task<TResponse> HandleAsync(
        TRequest request,
        RequestHandlerDelegate<TResponse> next,
        CancellationToken ct = default)
    {
        var requestId = requestContext.RequestId;
        var sliceName = typeof(TRequest).Name;
        var sw = Stopwatch.StartNew();

        logger.LogInformation("Haspra slice started: {Slice} RequestId={RequestId}", sliceName, requestId);

        var response = await next().ConfigureAwait(false);
        sw.Stop();

        if (response is IHaspraResult result)
        {
            if (result.IsSuccess)
            {
                logger.LogInformation(
                    "Haspra slice succeeded: {Slice} RequestId={RequestId} DurationMs={DurationMs}",
                    sliceName, requestId, sw.ElapsedMilliseconds);
            }
            else
            {
                logger.LogWarning(
                    "Haspra slice failed: {Slice} RequestId={RequestId} Gate={Gate} ErrorCode={ErrorCode} DurationMs={DurationMs}",
                    sliceName, requestId, result.Error?.Gate, result.Error?.ErrorCode, sw.ElapsedMilliseconds);
            }
        }
        else
        {
            logger.LogInformation(
                "Haspra slice completed: {Slice} RequestId={RequestId} DurationMs={DurationMs}",
                sliceName, requestId, sw.ElapsedMilliseconds);
        }

        return response;
    }
}
