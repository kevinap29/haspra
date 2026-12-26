using FluentValidation;
using Haspra.Core.Common;
using Haspra.Core.Data;
using Haspra.Core.Features.Approvals;
using Haspra.Core.Features.Audit;
using Haspra.Core.Features.McpTools;
using Haspra.Core.Features.Processes;
using Haspra.Core.Features.Security;
using Haspra.Core.Features.Settings;
using Haspra.Core.Features.Workspaces;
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
        services.PostConfigure<HaspraOptions>(opts => opts.Normalize());
        services.AddSingleton<ISdlcBundleConfigStore, SdlcBundleConfigStore>();
        services.AddSingleton<ISystemControlState, SystemControlState>();
        services.AddSingleton<ISessionRuleStore, SessionRuleStore>();
        services.AddSingleton<ILoopBreaker, LoopBreaker>();
        services.AddSingleton<IApprovalGateService, ApprovalGateService>();
        services.AddSingleton<IAuditRetentionPruner, AuditRetentionPruner>();
        services.AddScoped<IHaspraRequestContext, HaspraRequestContext>();

        services.AddSingleton<SqlitePragmaConnectionInterceptor>();
        services.AddDbContextFactory<HaspraDbContext>((sp, builder) =>
        {
            var paths = sp.GetRequiredService<IHaspraPathProvider>();
            paths.EnsureDirectoriesExist();
            var interceptor = sp.GetRequiredService<SqlitePragmaConnectionInterceptor>();
            builder.UseSqlite($"Data Source={paths.DatabaseFilePath};Mode=ReadWriteCreate;Pooling=True")
                   .AddInterceptors(interceptor);
        });
        services.AddSingleton<DbFirstSchemaInitializer>();

        // Pipeline execution order:
        // LoggingBehavior (outer) -> AuditBehavior (records ALLOWED/BLOCKED on unwind) -> ValidationBehavior -> SecurityGateBehavior -> Handler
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
        services.AddScoped<IRequestHandler<ApplyEditsCommand, Result<ApplyEditsOutput>>, ApplyEditsHandler>();
        services.AddScoped<IRequestHandler<RunChecksCommand, Result<RunChecksOutput>>, RunChecksHandler>();
        services.AddScoped<IRequestHandler<ResolveApprovalCommand, Result<ApprovalResolveResponse>>, ResolveApprovalHandler>();
        services.AddScoped<IRequestHandler<SetPausedCommand, Result<SetPausedOutput>>, SetPausedHandler>();
        services.AddScoped<IRequestHandler<SetAutoApproveCommand, Result<SystemModeDto>>, SetAutoApproveHandler>();
        services.AddScoped<IRequestHandler<DismissLoopBreakerCommand, Result<SystemModeDto>>, DismissLoopBreakerHandler>();
        services.AddScoped<IRequestHandler<RotateOAuthSecretCommand, Result<OAuthClientSecretRotationResult>>, RotateOAuthSecretHandler>();
        services.AddScoped<IRequestHandler<RevokePreviousOAuthSecretCommand, Result<TokenStatusDto>>, RevokePreviousOAuthSecretHandler>();
        services.AddScoped<IRequestHandler<RevokeOAuthSessionsCommand, Result<OAuthSessionsRevocationResult>>, RevokeOAuthSessionsHandler>();
        services.AddScoped<IRequestHandler<RotateTokenCommand, Result<StaticTokenRotationResult>>, RotateTokenHandler>();
        services.AddScoped<IRequestHandler<RevokePreviousTokenCommand, Result<TokenStatusDto>>, RevokePreviousTokenHandler>();
        services.AddScoped<IRequestHandler<GetSessionRulesQuery, Result<IReadOnlyList<SessionRuleDto>>>, GetSessionRulesHandler>();
        services.AddScoped<IRequestHandler<DeleteSessionRuleCommand, Result<bool>>, DeleteSessionRuleHandler>();
        services.AddScoped<IRequestHandler<ClearSessionRulesCommand, Result<bool>>, ClearSessionRulesHandler>();
        services.AddScoped<IRequestHandler<GetWorkspacesQuery, Result<IReadOnlyList<WorkspaceDto>>>, GetWorkspacesHandler>();
        services.AddScoped<IRequestHandler<CreateWorkspaceCommand, Result<WorkspaceDto>>, CreateWorkspaceHandler>();
        services.AddScoped<IRequestHandler<UpdateWorkspaceCommand, Result<WorkspaceDto>>, UpdateWorkspaceHandler>();
        services.AddScoped<IRequestHandler<DeleteWorkspaceCommand, Result<bool>>, DeleteWorkspaceHandler>();
        services.AddScoped<IRequestHandler<GetActiveProcessesQuery, Result<IReadOnlyList<ActiveProcessDto>>>, GetActiveProcessesHandler>();
        services.AddScoped<IRequestHandler<KillProcessCommand, Result<ActiveProcessDto>>, KillProcessHandler>();
        services.AddScoped<IRequestHandler<GetBootstrapStateQuery, Result<BootstrapStateDto>>, GetBootstrapStateHandler>();
        services.AddScoped<IRequestHandler<GetTokenSavingsTelemetryQuery, Result<TokenSavingsSummaryDto>>, GetTokenSavingsTelemetryHandler>();
        services.AddScoped<IRequestHandler<GetAuditLogsQuery, Result<IReadOnlyList<AuditEntryDto>>>, GetAuditLogsHandler>();
        services.AddScoped<IRequestHandler<ExportAuditJsonlCommand, Result<int>>, ExportAuditJsonlHandler>();
        services.AddScoped<IRequestHandler<ValidateSdlcBundleQuery, Result<SdlcBundleStatusDto>>, ValidateSdlcBundleHandler>();
        services.AddScoped<IRequestHandler<UpdateSdlcBundleCommand, Result<SdlcBundleStatusDto>>, UpdateSdlcBundleHandler>();

        return services;
    }
}
