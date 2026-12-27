using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Haspra.Core;
using Haspra.Core.Common;
using Haspra.Core.Data;
using Haspra.Execution;
using Haspra.Host.Authentication;
using Haspra.Host.Cli;
using Haspra.Host.Configuration;
using Haspra.Host.Endpoints;
using Haspra.Host.Mcp;
using Haspra.Host.Middleware;
using Haspra.Host.Services;
using Haspra.Security;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Haspra.Host;

public static class HaspraHostEntryPoint
{
    public static async Task<int> RunAsync(string[] args)
    {
        // Silently remove any leftover .old executable or bundle backup directories left behind by a Windows self-update
        SelfUpdateCommand.CleanupStaleBackupBinary();

        var standaloneCliExit = await CliCommandHandler.TryHandleStandaloneAsync(args);
        if (standaloneCliExit.HasValue)
        {
            return standaloneCliExit.Value;
        }

        // Glama Step 2 & local IDE stdio MCP mode: zero port binding, logs strictly to stderr
        if (StdioHostRunner.IsStdioInvocation(args))
        {
            return await StdioHostRunner.RunAsync(args);
        }

        // Prevent CommandLineConfigurationProvider from throwing on Haspra CLI switches (e.g. --non-interactive)
        var isCliInvocation = CliCommandHandler.IsCliInvocation(args);
        var builderArgs = isCliInvocation ? Array.Empty<string>() : args;
        var builder = WebApplication.CreateBuilder(builderArgs);

        if (isCliInvocation)
        {
            // Keep CLI stdout 100% pure for structured commands like `haspra doctor --json` (no EF Core info logs on stdout)
            builder.Logging.ClearProviders();
        }
        else
        {
            // Cut repetitive EF Core SQL info noise in daemon logs while preserving warnings and errors
            builder.Logging.AddFilter(DbLoggerCategory.Database.Command.Name, LogLevel.Warning);
        }

        var customDataDir = Environment.GetEnvironmentVariable("HASPRA_DATA_DIR");
        var defaultPaths = new HaspraPathProvider(customDataDir);
        defaultPaths.EnsureDirectoriesExist();

        if (File.Exists(defaultPaths.ConfigFilePath))
        {
            builder.Configuration.AddJsonFile(defaultPaths.ConfigFilePath, optional: true, reloadOnChange: false);
        }

        // Consistent binding order: flat root config.json first, optional nested "Haspra" section override second.
        // Uses HaspraOptionsBinder for replace semantics on list properties (instead of ConfigurationBinder append).
        builder.Services
            .AddOptions<HaspraOptions>()
            .Configure<IConfiguration>((opts, config) => HaspraOptionsBinder.Bind(config, opts))
            .PostConfigure(opts => opts.Normalize())
            .ValidateOnStart();

        var configuredOptions = HaspraOptionsBinder.Bind(builder.Configuration);

        // Dual-Port Kestrel (:5100 MCP & :5101 Admin) — NEVER add UseHttpsRedirection()
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.Limits.MaxRequestBodySize = configuredOptions.MaxRequestBodyBytes;
            kestrel.Listen(IPAddress.Loopback, configuredOptions.McpPort);
            kestrel.Listen(IPAddress.Loopback, configuredOptions.AdminPort);
        });

        builder.Services.Configure<ForwardedHeadersOptions>(opts =>
        {
            opts.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            opts.KnownProxies.Add(IPAddress.Loopback);
            opts.KnownProxies.Add(IPAddress.IPv6Loopback);
        });

        builder.Services.AddHaspraSecurity(overrideDataDir: customDataDir);
        builder.Services.AddHaspraCore();
        builder.Services.AddHaspraExecution();

        builder.Services.AddSingleton<IEmbeddedSdlcPackProvider, EmbeddedSdlcPackProvider>();
        builder.Services.AddSingleton<AdminNonceProvider>();
        builder.Services.AddSingleton<AuthFailureRateLimiter>();
        builder.Services.AddSingleton<AuthAuditAndRateLimitService>();
        builder.Services.AddSingleton<SseEventHub>();
        builder.Services.AddSingleton<IHaspraEventBroadcaster>(sp => sp.GetRequiredService<SseEventHub>());
        builder.Services.AddScoped<HaspraMcpTools>();
        // Registered first so Generic Host stops it LAST (reverse order), keeping the shutdown EventWaitHandle open during hosted service teardown.
        builder.Services.AddHostedService<WindowsShutdownSignalHostedService>();
        builder.Services.AddHostedService<SpillPurgeHostedService>();
        builder.Services.AddHostedService<SecretsFileWatcherHostedService>();
        builder.Services.AddHostedService<AuditRetentionHostedService>();

        builder.Services
            .AddMcpServer(options =>
            {
                options.ServerInfo = new() { Name = "haspra", Version = HaspraVersion.Current };
                options.ServerInstructions = HaspraMcpTools.ServerInstructions;
            })
            .WithHttpTransport(options =>
            {
                options.Stateless = true;
            })
            .AddAuthorizationFilters()
            .WithTools<HaspraMcpTools>();

        builder.Services
            .AddAuthentication(HaspraMcpBearerAuthenticationOptions.SchemeName)
            .AddScheme<HaspraMcpBearerAuthenticationOptions, HaspraMcpBearerAuthenticationHandler>(
                HaspraMcpBearerAuthenticationOptions.SchemeName, _ => { });

        builder.Services.AddAuthorizationBuilder()
            .AddPolicy(HaspraMcpBearerAuthenticationOptions.SchemeName, policy =>
            {
                policy.AddAuthenticationSchemes(HaspraMcpBearerAuthenticationOptions.SchemeName);
                policy.RequireAuthenticatedUser();
            });

        await using var app = builder.Build();

        var pathProvider = app.Services.GetRequiredService<IHaspraPathProvider>();
        var authService = app.Services.GetRequiredService<IBearerTokenAuthService>();
        var pathGuard = app.Services.GetRequiredService<IWorkspacePathGuard>();
        var gitContextService = app.Services.GetService<IGitContextService>();
        var embeddedSdlcPack = app.Services.GetService<IEmbeddedSdlcPackProvider>();
        var dbContextFactory = app.Services.GetService<IDbContextFactory<HaspraDbContext>>();
        var dbInitializerForCli = app.Services.GetService<DbFirstSchemaInitializer>();

        // Pass pre-bound configuredOptions so 'haspra check-config' / 'haspra doctor' / 'haspra init' / 'haspra setup' never crash with unhandled OptionsValidationException
        var cliExitCode = await CliCommandHandler.TryHandleAsync(
            args,
            pathProvider,
            authService,
            pathGuard,
            Options.Create(configuredOptions),
            dbContextFactory: dbContextFactory,
            dbInitializer: dbInitializerForCli,
            gitContextService: gitContextService,
            embeddedSdlcPack: embeddedSdlcPack);
        if (cliExitCode.HasValue)
        {
            return cliExitCode.Value;
        }

        await CliCommandHandler.EnsureDefaultConfigFileAsync(pathProvider);

        var dbInitializer = app.Services.GetRequiredService<DbFirstSchemaInitializer>();
        await dbInitializer.InitializeAsync();
        var bootstrapResult = await authService.EnsureInitializedAsync();
        CliCommandHandler.PrintBootstrapSecretsIfCreated(bootstrapResult);

        var boundaryJsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);

        // Global HTTP exception & 413 payload-limit boundary (zero stack trace leakage)
        app.Use(async (context, next) =>
        {
            try
            {
                await next().ConfigureAwait(false);
            }
            catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
            {
                if (!context.Response.HasStarted)
                {
                    context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
                    context.Response.ContentType = "application/json";
                    await context.Response.WriteAsync(
                        JsonSerializer.Serialize(new
                        {
                            errorCode = HaspraErrorCodes.PayloadTooLarge,
                            message = "Request body exceeds MaxRequestBodyBytes."
                        }, boundaryJsonOptions)).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Haspra.HttpBoundary");
                var redactor = context.RequestServices.GetService<IOutputRedactor>();
                var safeMsg = redactor is not null ? redactor.Redact(ex.Message) : "[REDACTED_ERROR]";
                logger.LogError(
                    "Unhandled {ExceptionType} while processing HTTP {Method} {Path}: {SafeMessage}",
                    ex.GetType().Name,
                    context.Request.Method,
                    context.Request.Path,
                    safeMsg);
                if (!context.Response.HasStarted)
                {
                    context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                    context.Response.ContentType = "application/json";
                    await context.Response.WriteAsync(
                        JsonSerializer.Serialize(new
                        {
                            errorCode = HaspraErrorCodes.InternalError,
                            message = "An unexpected internal error occurred."
                        }, boundaryJsonOptions)).ConfigureAwait(false);
                }
            }
        });

        // Capture whether the direct TCP peer is loopback BEFORE ForwardedHeaders rewrites RemoteIpAddress
        app.Use(async (context, next) =>
        {
            var remoteIp = context.Connection.RemoteIpAddress;
            context.Items[HaspraMcpBearerAuthenticationHandler.DirectPeerIsLoopbackItemKey] =
                remoteIp is null || IPAddress.IsLoopback(remoteIp);
            await next().ConfigureAwait(false);
        });

        app.UseForwardedHeaders();
        app.UseMiddleware<DualPortSecurityMiddleware>();
        app.UseAuthentication();
        app.UseAuthorization();

        app.MapHaspraDiscoveryAndHealth();
        app.MapHaspraOAuthEndpoints();
        app.MapHaspraAdminEndpoints();
        app.MapMcp("/mcp").RequireAuthorization(HaspraMcpBearerAuthenticationOptions.SchemeName);

        try
        {
            await app.RunAsync();
            return 0;
        }
        catch (Exception ex) when (
            ex is AddressInUseException ||
            ex.InnerException is AddressInUseException ||
            ex.InnerException is SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse })
        {
            Console.Error.WriteLine(
                $"Port {configuredOptions.McpPort}/{configuredOptions.AdminPort} already in use — another Haspra instance may already be running.");
            return 1;
        }
    }
}
