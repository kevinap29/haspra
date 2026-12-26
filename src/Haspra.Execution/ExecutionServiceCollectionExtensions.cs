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
        services.AddSingleton<IAtomicEditEngine, AtomicEditEngine>();
        services.AddSingleton<IProcessGuardFactory, PlatformProcessGuardFactory>();
        services.AddTransient<IProcessGuard>(sp => sp.GetRequiredService<IProcessGuardFactory>().CreatePerProcessGuard());
        services.AddSingleton<ActiveProcessRegistry>();
        services.AddSingleton<IActiveProcessRegistry>(sp => sp.GetRequiredService<ActiveProcessRegistry>());
        services.AddSingleton<IControlledProcessRunner, ControlledProcessRunner>();
        services.AddSingleton<INativeVerifyGateRunner, NativeVerifyGateRunner>();
        return services;
    }
}
