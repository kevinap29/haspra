using FluentValidation;
using Haspra.Core.Common;
using Haspra.Core.Data;
using Haspra.Core.Features.McpTools;
using Haspra.Core.Mediator;
using Haspra.Core.Mediator.Behaviors;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Haspra.Core;

public static class CoreServiceCollectionExtensions
{
    public static IServiceCollection AddHaspraCore(this IServiceCollection services)
    {
        services.AddSingleton<IValidateOptions<HaspraOptions>, HaspraOptionsValidator>();
        services.AddSingleton<ISystemControlState, SystemControlState>();

        services.AddSingleton<SqlitePragmaConnectionInterceptor>();
        services.AddDbContextFactory<HaspraDbContext>((sp, builder) =>
        {
            var paths = sp.GetRequiredService<IHaspraPathProvider>();
            paths.EnsureDirectoriesExist();
            var interceptor = sp.GetRequiredService<SqlitePragmaConnectionInterceptor>();
            builder.UseSqlite($"Data Source={paths.DatabaseFilePath};Mode=ReadWriteCreate;Cache=Shared")
                   .AddInterceptors(interceptor);
        });
        services.AddSingleton<DbFirstSchemaInitializer>();

        services.AddScoped<IMediator, HaspraMediator>();
        services.AddScoped(typeof(IPipelineBehavior<,>), typeof(LoggingBehavior<,>));
        services.AddScoped(typeof(IPipelineBehavior<,>), typeof(AuditBehavior<,>));
        services.AddScoped(typeof(IPipelineBehavior<,>), typeof(ValidationBehavior<,>));
        services.AddScoped(typeof(IPipelineBehavior<,>), typeof(SecurityGateBehavior<,>));

        services.AddValidatorsFromAssemblyContaining<ListWorkspacesQueryValidator>();

        services.AddScoped<IRequestHandler<ListWorkspacesQuery, Result<ListWorkspacesOutput>>, ListWorkspacesHandler>();
        services.AddScoped<IRequestHandler<BatchSearchQuery, Result<BatchSearchOutput>>, BatchSearchHandler>();
        services.AddScoped<IRequestHandler<QuickOutlineQuery, Result<QuickOutlineOutput>>, QuickOutlineHandler>();
        services.AddScoped<IRequestHandler<ReadSlicesQuery, Result<ReadSlicesOutput>>, ReadSlicesHandler>();
        services.AddScoped<IRequestHandler<GitStatusDiffQuery, Result<GitStatusDiffOutput>>, GitStatusDiffHandler>();
        services.AddScoped<IRequestHandler<LoadSdlcContextQuery, Result<LoadSdlcContextOutput>>, LoadSdlcContextHandler>();

        return services;
    }
}
