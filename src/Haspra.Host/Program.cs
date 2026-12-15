using System.Net;
using System.Net.Sockets;
using Haspra.Core;
using Haspra.Core.Common;
using Haspra.Core.Data;
using Haspra.Execution;
using Haspra.Host.Authentication;
using Haspra.Host.Cli;
using Haspra.Host.Endpoints;
using Haspra.Host.Mcp;
using Haspra.Host.Middleware;
using Haspra.Host.Services;
using Haspra.Security;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

var customDataDir = Environment.GetEnvironmentVariable("HASPRA_DATA_DIR");
var defaultPaths = new HaspraPathProvider(customDataDir);
defaultPaths.EnsureDirectoriesExist();

if (File.Exists(defaultPaths.ConfigFilePath))
    builder.Configuration.AddJsonFile(defaultPaths.ConfigFilePath, optional: true, reloadOnChange: false);

builder.Services
    .AddOptions<HaspraOptions>()
    .Bind(builder.Configuration.GetSection(HaspraOptions.SectionName))
    .Bind(builder.Configuration)
    .ValidateOnStart();

var configuredOptions = new HaspraOptions();
builder.Configuration.Bind(configuredOptions);
builder.Configuration.GetSection(HaspraOptions.SectionName).Bind(configuredOptions);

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

builder.Services.AddSingleton<AdminNonceProvider>();
builder.Services.AddSingleton<AuthFailureRateLimiter>();
builder.Services.AddSingleton<IHaspraEventBroadcaster, NoOpEventBroadcaster>();
builder.Services.AddScoped<HaspraMcpTools>();
builder.Services.AddHostedService<SpillPurgeHostedService>();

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

var app = builder.Build();

var pathProvider = app.Services.GetRequiredService<IHaspraPathProvider>();
var authService = app.Services.GetRequiredService<IBearerTokenAuthService>();
var optsMonitor = app.Services.GetRequiredService<IOptions<HaspraOptions>>();

var cliExitCode = await CliCommandHandler.TryHandleAsync(args, pathProvider, authService, optsMonitor);
if (cliExitCode.HasValue)
{
    Environment.ExitCode = cliExitCode.Value;
    return;
}

var dbInitializer = app.Services.GetRequiredService<DbFirstSchemaInitializer>();
await dbInitializer.InitializeAsync();
var bootstrapResult = await authService.EnsureInitializedAsync();
CliCommandHandler.PrintBootstrapSecretsIfCreated(bootstrapResult);

app.UseForwardedHeaders();
app.UseMiddleware<DualPortSecurityMiddleware>();
app.UseAuthentication();
app.UseAuthorization();

app.MapHaspraDiscoveryAndHealth();
app.MapHaspraMcpEndpoint();

try
{
    await app.RunAsync();
}
catch (IOException ex) when (ex.InnerException is SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse })
{
    Console.Error.WriteLine(
        $"Port {optsMonitor.Value.McpPort}/{optsMonitor.Value.AdminPort} already in use — another Haspra instance may already be running.");
    Environment.ExitCode = 1;
}

public partial class Program;
