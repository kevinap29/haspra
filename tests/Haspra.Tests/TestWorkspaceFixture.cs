using Haspra.Core;
using Haspra.Core.Common;
using Haspra.Core.Data;
using Haspra.Execution;
using Haspra.Host.Services;
using Haspra.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Haspra.Tests;

internal sealed class TestWorkspaceFixture : IDisposable
{
    public string TempRoot { get; }
    public string DataDir { get; }
    public string WorkspaceDir { get; }
    public string SdlcDir { get; }

    public TestWorkspaceFixture()
    {
        TempRoot = Path.Combine(Path.GetTempPath(), "haspra-tests-" + Guid.NewGuid().ToString("N")[..10]);
        DataDir = Path.Combine(TempRoot, "data");
        WorkspaceDir = Path.Combine(TempRoot, "workspace");
        SdlcDir = Path.Combine(TempRoot, "sdlc-bundle");

        Directory.CreateDirectory(DataDir);
        Directory.CreateDirectory(WorkspaceDir);
        Directory.CreateDirectory(SdlcDir);
    }

    public ServiceProvider BuildServices(Action<HaspraOptions>? configure = null)
    {
        var services = new ServiceCollection();
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Warning));
        services.Configure<HaspraOptions>(opts =>
        {
            opts.SdlcBundlePath = SdlcDir;
            opts.Workspaces =
            [
                new WorkspaceSeedOptions
                {
                    Alias = "demo",
                    RootPath = WorkspaceDir,
                    Enabled = true,
                    Policy = "AskApprove",
                    AutoApproveOverride = "FollowGlobal",
                    ProtectedBranches = ["main", "master", "production"]
                }
            ];
            configure?.Invoke(opts);
        });

        services.AddHaspraSecurity(overrideDataDir: DataDir);
        services.AddHaspraCore();
        services.AddHaspraExecution();
        services.AddSingleton<IHaspraEventBroadcaster, NoOpEventBroadcaster>();

        return services.BuildServiceProvider();
    }

    public void Dispose()
    {
        try { if (Directory.Exists(TempRoot)) Directory.Delete(TempRoot, recursive: true); } catch { }
    }
}
