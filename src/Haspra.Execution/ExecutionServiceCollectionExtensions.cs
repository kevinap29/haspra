using Haspra.Core.Common;
using Microsoft.Extensions.DependencyInjection;

namespace Haspra.Execution;

public static class ExecutionServiceCollectionExtensions
{
    public static IServiceCollection AddHaspraExecution(this IServiceCollection services)
    {
        services.AddSingleton<ISpillCacheStore, SpillCacheStore>();
        services.AddSingleton<ICodeSearchEngine, CodeSearchEngine>();
        services.AddSingleton<IOutlineExtractor, OutlineExtractor>();
        services.AddSingleton<IGitContextService, GitContextService>();
        return services;
    }
}
