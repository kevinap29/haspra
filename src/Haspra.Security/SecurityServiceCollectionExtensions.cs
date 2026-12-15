using Haspra.Core.Common;
using Microsoft.Extensions.DependencyInjection;

namespace Haspra.Security;

public static class SecurityServiceCollectionExtensions
{
    public static IServiceCollection AddHaspraSecurity(
        this IServiceCollection services,
        string? overrideDataDir = null,
        string? overrideCacheDir = null)
    {
        services.AddSingleton<IHaspraPathProvider>(_ => new HaspraPathProvider(overrideDataDir, overrideCacheDir));

        if (OperatingSystem.IsWindows())
            services.AddSingleton<ISecretProtector, WindowsDpapiSecretProtector>();
        else
            services.AddSingleton<ISecretProtector, UnixFileModeSecretProtector>();

        services.AddSingleton<BearerTokenAuthService>();
        services.AddSingleton<IBearerTokenAuthService>(sp => sp.GetRequiredService<BearerTokenAuthService>());
        services.AddSingleton<IWorkspacePathGuard, WorkspacePathGuard>();
        services.AddSingleton<IGitIgnoreMatcher, NestedGitIgnoreMatcher>();
        services.AddSingleton<IOutputRedactor, OutputRedactor>();
        services.AddSingleton<ISdlcGuardrailBridge, SdlcGuardrailBridge>();
        services.AddSingleton<OAuth21Service>();
        services.AddSingleton<IOAuth21Service>(sp => sp.GetRequiredService<OAuth21Service>());

        return services;
    }
}
