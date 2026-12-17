using System.Security.Cryptography;
using System.Text;
using Haspra.Core.Common;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Haspra.Host.Services;

public sealed class WindowsShutdownSignalHostedService : IHostedService, IDisposable
{
    private readonly IHostApplicationLifetime _appLifetime;
    private readonly ILogger<WindowsShutdownSignalHostedService> _logger;
    private readonly object _sync = new();
    private EventWaitHandle? _shutdownEvent;
    private RegisteredWaitHandle? _registeredWait;
    private bool _disposed;
    private int _shutdownTriggered;

    public WindowsShutdownSignalHostedService(
        IHaspraPathProvider pathProvider,
        IHostApplicationLifetime appLifetime,
        ILogger<WindowsShutdownSignalHostedService> logger)
    {
        ArgumentNullException.ThrowIfNull(pathProvider);
        ArgumentNullException.ThrowIfNull(appLifetime);
        ArgumentNullException.ThrowIfNull(logger);

        _appLifetime = appLifetime;
        _logger = logger;
        EventName = BuildShutdownEventName(pathProvider.DataDirectory);
    }

    public string EventName { get; }

    public static string BuildShutdownEventName(string dataDirectory)
    {
        if (string.IsNullOrWhiteSpace(dataDirectory))
        {
            throw new ArgumentException("Data directory cannot be empty.", nameof(dataDirectory));
        }

        var normalized = Path.GetFullPath(dataDirectory.Trim())
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .ToUpperInvariant();
        var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        var hex16 = Convert.ToHexStringLower(hashBytes)[..16];
        return $"Local\\Haspra.Daemon.Shutdown.{hex16}";
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            return Task.CompletedTask;
        }

        lock (_sync)
        {
            if (_disposed || _shutdownEvent is not null)
            {
                return Task.CompletedTask;
            }

            EventWaitHandle? evt = null;
            try
            {
                evt = new EventWaitHandle(
                    initialState: false,
                    mode: EventResetMode.ManualReset,
                    name: EventName,
                    out var createdNew);

                if (!createdNew)
                {
                    try { evt.Reset(); } catch { }
                }

                Interlocked.Exchange(ref _shutdownTriggered, 0);
                _shutdownEvent = evt;
                _registeredWait = ThreadPool.RegisterWaitForSingleObject(
                    evt,
                    OnShutdownSignaled,
                    state: null,
                    millisecondsTimeOutInterval: Timeout.Infinite,
                    executeOnlyOnce: true);

                _logger.LogDebug(
                    "Registered Windows cooperative shutdown signal '{EventName}' (createdNew={CreatedNew}).",
                    EventName,
                    createdNew);
            }
            catch (Exception ex)
            {
                _registeredWait = null;
                _shutdownEvent = null;
                try { evt?.Dispose(); } catch { }
                _logger.LogWarning(ex, "Unable to register Windows cooperative shutdown signal '{EventName}'.", EventName);
            }
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        ReleaseWaitResources();
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        ReleaseWaitResources();
    }

    private void OnShutdownSignaled(object? state, bool timedOut)
    {
        if (timedOut)
        {
            return;
        }

        if (Interlocked.Exchange(ref _shutdownTriggered, 1) != 0)
        {
            return;
        }

        _logger.LogInformation(
            "Received Windows cooperative shutdown signal '{EventName}'. Initiating graceful host shutdown.",
            EventName);

        try
        {
            _appLifetime.StopApplication();
        }
        catch (ObjectDisposedException)
        {
            // Host lifetime already disposed during teardown.
        }
    }

    private void ReleaseWaitResources()
    {
        RegisteredWaitHandle? registeredWait;
        EventWaitHandle? shutdownEvent;

        lock (_sync)
        {
            registeredWait = _registeredWait;
            _registeredWait = null;
            shutdownEvent = _shutdownEvent;
            _shutdownEvent = null;
        }

        if (registeredWait is not null)
        {
            try { registeredWait.Unregister(null); } catch { }
        }

        if (shutdownEvent is not null)
        {
            try { shutdownEvent.Dispose(); } catch { }
        }
    }
}
