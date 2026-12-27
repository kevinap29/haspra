using Haspra.Core;
using Haspra.Core.Common;
using Haspra.Core.Data;
using Haspra.Execution;
using Haspra.Host.Configuration;
using Haspra.Host.Mcp;
using Haspra.Host.Services;
using Haspra.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Haspra.Host;

/// <summary>
/// Optional local <c>--stdio</c> MCP transport runner for local IDE clients and Glama.ai MCP Inspector.
/// Routes all diagnostics strictly to <c>stderr</c>, suppresses ConsoleLifetime startup banners,
/// and never binds TCP ports (<c>:5100</c>/<c>:5101</c>) so <c>stdout</c> remains 100% pure MCP JSON-RPC.
/// </summary>
public static class StdioHostRunner
{
    public static bool IsStdioInvocation(string[] args) =>
        args.Any(a => string.Equals(a?.Trim(), "--stdio", StringComparison.OrdinalIgnoreCase));

    public static async Task<int> RunAsync(string[] args, CancellationToken ct = default)
    {
        using var host = BuildHost(args);
        var initializer = host.Services.GetRequiredService<DbFirstSchemaInitializer>();
        await initializer.InitializeAsync(ct).ConfigureAwait(false);
        await host.RunAsync(ct).ConfigureAwait(false);
        return 0;
    }

    public static IHost BuildHost(
        string[] args,
        string? overrideDataDir = null,
        string? overrideCacheDir = null,
        Action<IConfigurationBuilder>? configureConfig = null,
        Stream? inputStream = null,
        Stream? outputStream = null)
    {
        var filteredArgs = args
            .Where(a => !string.Equals(a?.Trim(), "--stdio", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            Args = filteredArgs
        });

        var customDataDir = overrideDataDir ?? Environment.GetEnvironmentVariable("HASPRA_DATA_DIR");
        var defaultPaths = new HaspraPathProvider(customDataDir, overrideCacheDir);
        defaultPaths.EnsureDirectoriesExist();

        if (File.Exists(defaultPaths.ConfigFilePath))
        {
            builder.Configuration.AddJsonFile(defaultPaths.ConfigFilePath, optional: true, reloadOnChange: false);
        }

        configureConfig?.Invoke(builder.Configuration);

        // CRITICAL: Strictly redirect ALL logs to stderr and silence ConsoleLifetime stdout banners.
        builder.Logging.ClearProviders();
        builder.Logging.AddConsole(consoleOptions =>
        {
            consoleOptions.LogToStandardErrorThreshold = LogLevel.Trace;
        });
        builder.Logging.AddFilter(DbLoggerCategory.Database.Command.Name, LogLevel.Warning);
        builder.Services.Configure<ConsoleLifetimeOptions>(o => o.SuppressStatusMessages = true);

        builder.Services
            .AddOptions<HaspraOptions>()
            .Configure<IConfiguration>((opts, config) => HaspraOptionsBinder.Bind(config, opts))
            .PostConfigure(opts => opts.Normalize())
            .ValidateOnStart();

        builder.Services.AddHaspraSecurity(overrideDataDir: customDataDir, overrideCacheDir: overrideCacheDir);
        builder.Services.AddHaspraCore();
        builder.Services.AddHaspraExecution();

        builder.Services.AddSingleton<IEmbeddedSdlcPackProvider, EmbeddedSdlcPackProvider>();
        builder.Services.AddSingleton<IHaspraEventBroadcaster, NoOpEventBroadcaster>();
        builder.Services.AddScoped<HaspraMcpTools>();
        builder.Services.AddHostedService<SpillPurgeHostedService>();

        var mcpBuilder = builder.Services
            .AddMcpServer(options =>
            {
                options.ServerInfo = new() { Name = "haspra", Version = HaspraVersion.Current };
                options.ServerInstructions = HaspraMcpTools.ServerInstructions;
            })
            .AddHaspraMcpTools();

        if (inputStream is not null && outputStream is not null)
        {
            mcpBuilder.WithStreamServerTransport(inputStream, outputStream);
        }
        else
        {
            mcpBuilder.WithStdioServerTransport();
        }

        return builder.Build();
    }
}
