using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;

namespace Haspra.Core.Mediator;

public interface IRequest<out TResponse>
{
}

public interface IMcpToolRequest
{
    string ToolName { get; }
    string WorkspaceAlias { get; }
    IReadOnlyList<string> TargetRelativePaths { get; }
    bool AllowNonExistentTargets => false;
}

public interface IRequestHandler<in TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    Task<TResponse> HandleAsync(TRequest request, CancellationToken ct = default);
}

public delegate Task<TResponse> RequestHandlerDelegate<TResponse>();

public interface IPipelineBehavior<in TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    Task<TResponse> HandleAsync(
        TRequest request,
        RequestHandlerDelegate<TResponse> next,
        CancellationToken ct = default);
}

public interface IMediator
{
    Task<TResponse> SendAsync<TResponse>(IRequest<TResponse> request, CancellationToken ct = default);
}

public sealed class HaspraMediator(IServiceProvider serviceProvider) : IMediator
{
    private static readonly ConcurrentDictionary<(Type RequestType, Type ResponseType), object> WrapperCache = new();

    public Task<TResponse> SendAsync<TResponse>(IRequest<TResponse> request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var key = (request.GetType(), typeof(TResponse));
        var wrapper = (RequestHandlerWrapper<TResponse>)WrapperCache.GetOrAdd(
            key,
            static k =>
            {
                var wrapperType = typeof(RequestHandlerWrapperImpl<,>).MakeGenericType(k.RequestType, k.ResponseType);
                return Activator.CreateInstance(wrapperType)!;
            });

        return wrapper.HandleAsync(request, serviceProvider, ct);
    }

    private abstract class RequestHandlerWrapper<TResponse>
    {
        public abstract Task<TResponse> HandleAsync(
            IRequest<TResponse> request,
            IServiceProvider sp,
            CancellationToken ct);
    }

    private sealed class RequestHandlerWrapperImpl<TRequest, TResponse> : RequestHandlerWrapper<TResponse>
        where TRequest : IRequest<TResponse>
    {
        public override Task<TResponse> HandleAsync(
            IRequest<TResponse> request,
            IServiceProvider sp,
            CancellationToken ct)
        {
            var typedRequest = (TRequest)request;
            var handler = sp.GetRequiredService<IRequestHandler<TRequest, TResponse>>();
            var behaviors = sp.GetServices<IPipelineBehavior<TRequest, TResponse>>().ToList();

            RequestHandlerDelegate<TResponse> pipeline = () => handler.HandleAsync(typedRequest, ct);

            for (var i = behaviors.Count - 1; i >= 0; i--)
            {
                var behavior = behaviors[i];
                var next = pipeline;
                pipeline = () => behavior.HandleAsync(typedRequest, next, ct);
            }

            return pipeline();
        }
    }
}
