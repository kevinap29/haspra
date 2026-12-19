using Haspra.Core.Common;
using Haspra.Security;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Haspra.Host.Services;

public sealed class SecretsFileWatcherHostedService(
    IHaspraPathProvider pathProvider,
    IBearerTokenAuthService authService,
    IHaspraEventBroadcaster broadcaster,
    ILogger<SecretsFileWatcherHostedService> logger,
    IOutputRedactor? outputRedactor = null) : IHostedService, IDisposable
{
    private readonly IOutputRedactor _outputRedactor = outputRedactor ?? new OutputRedactor();
    private FileSystemWatcher? _watcher;
    private readonly SemaphoreSlim _reloadGate = new(1, 1);
    private CancellationTokenSource? _shutdownCts;
    private int _disposed;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return Task.CompletedTask;
        }

        var newCts = new CancellationTokenSource();
        var previousCts = Interlocked.Exchange(ref _shutdownCts, newCts);
        if (previousCts is not null)
        {
            try { previousCts.Cancel(); } catch (ObjectDisposedException) { }
            try { previousCts.Dispose(); } catch (ObjectDisposedException) { }
        }

        if (Volatile.Read(ref _disposed) != 0)
        {
            var ctsToDispose = Interlocked.Exchange(ref _shutdownCts, null);
            if (ctsToDispose is not null)
            {
                try { ctsToDispose.Cancel(); } catch (ObjectDisposedException) { }
                try { ctsToDispose.Dispose(); } catch (ObjectDisposedException) { }
            }

            return Task.CompletedTask;
        }

        FileSystemWatcher? watcher = null;
        try
        {
            pathProvider.EnsureDirectoriesExist();
            var dir = Path.GetDirectoryName(pathProvider.SecretsFilePath);
            var fileName = Path.GetFileName(pathProvider.SecretsFilePath);

            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir) && !string.IsNullOrWhiteSpace(fileName))
            {
                watcher = new FileSystemWatcher(dir)
                {
                    Filter = "*",
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime,
                    IncludeSubdirectories = false,
                    EnableRaisingEvents = false
                };

                watcher.Changed += OnSecretsFileEvent;
                watcher.Created += OnSecretsFileEvent;
                watcher.Renamed += OnSecretsFileRenamed;

                if (Volatile.Read(ref _disposed) != 0 ||
                    !ReferenceEquals(Volatile.Read(ref _shutdownCts), newCts) ||
                    newCts.IsCancellationRequested)
                {
                    DisposeWatcherInstance(watcher);
                    return Task.CompletedTask;
                }

                watcher.EnableRaisingEvents = true;

                var previousWatcher = Interlocked.Exchange(ref _watcher, watcher);
                if (previousWatcher is not null)
                {
                    DisposeWatcherInstance(previousWatcher);
                }

                if (Volatile.Read(ref _disposed) != 0 ||
                    !ReferenceEquals(Volatile.Read(ref _shutdownCts), newCts) ||
                    newCts.IsCancellationRequested)
                {
                    DisposeWatcher();
                }
            }
        }
        catch (Exception ex)
        {
            if (watcher is not null && !ReferenceEquals(Volatile.Read(ref _watcher), watcher))
            {
                DisposeWatcherInstance(watcher);
            }

            var baseEx = ex.GetBaseException();
            logger.LogWarning(
                "Unable to start FileSystemWatcher for secrets.dat; on-demand reload remains active ({ExceptionType}): {SafeMessage}",
                baseEx.GetType().Name,
                _outputRedactor.Redact(baseEx.Message));
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        DisposeWatcher();
        var cts = Volatile.Read(ref _shutdownCts);
        if (cts is not null)
        {
            try { cts.Cancel(); } catch (ObjectDisposedException) { }
        }

        return Task.CompletedTask;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        DisposeWatcher();

        var cts = Interlocked.Exchange(ref _shutdownCts, null);
        if (cts is not null)
        {
            try { cts.Cancel(); } catch (ObjectDisposedException) { }
            try { cts.Dispose(); } catch (ObjectDisposedException) { }
        }

        try { _reloadGate.Dispose(); } catch (ObjectDisposedException) { }
    }

    private void OnSecretsFileEvent(object sender, FileSystemEventArgs e)
    {
        if (IsTargetSecretsFile(e.FullPath))
        {
            _ = TriggerReloadAndBroadcastAsync();
        }
    }

    private void OnSecretsFileRenamed(object sender, RenamedEventArgs e)
    {
        if (IsTargetSecretsFile(e.FullPath))
        {
            _ = TriggerReloadAndBroadcastAsync();
        }
    }

    private bool IsTargetSecretsFile(string? candidatePath)
    {
        if (string.IsNullOrWhiteSpace(candidatePath)) return false;
        var cmp = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        return string.Equals(Path.GetFullPath(candidatePath), Path.GetFullPath(pathProvider.SecretsFilePath), cmp);
    }

    internal async Task TriggerReloadAndBroadcastAsync()
    {
        if (Volatile.Read(ref _disposed) != 0) return;

        CancellationToken ct;
        var cts = Volatile.Read(ref _shutdownCts);
        if (cts is null)
        {
            ct = CancellationToken.None;
        }
        else
        {
            try
            {
                ct = cts.Token;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
        }

        if (ct.IsCancellationRequested || Volatile.Read(ref _disposed) != 0) return;

        bool acquired;
        try
        {
            acquired = await _reloadGate.WaitAsync(0, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            return;
        }

        if (!acquired)
        {
            return;
        }

        try
        {
            // Short debounce so atomic temp-file rename settles cleanly on NTFS/ext4
            await Task.Delay(120, ct).ConfigureAwait(false);
            var updated = await authService.ReloadIfChangedAndCheckUpdatedAsync(ct).ConfigureAwait(false);
            if (updated)
            {
                var status = await authService.GetStatusAsync(ct).ConfigureAwait(false);
                await broadcaster.PublishAsync("token_status_changed", status, ct).ConfigureAwait(false);
                logger.LogInformation("Hot-reloaded secrets.dat after external update and broadcast token_status_changed.");
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception ex)
        {
            var baseEx = ex.GetBaseException();
            logger.LogWarning(
                "Failed to hot-reload secrets.dat from FileSystemWatcher notification ({ExceptionType}): {SafeMessage}",
                baseEx.GetType().Name,
                _outputRedactor.Redact(baseEx.Message));
        }
        finally
        {
            try
            {
                _reloadGate.Release();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    private void DisposeWatcher()
    {
        var watcher = Interlocked.Exchange(ref _watcher, null);
        if (watcher is not null)
        {
            DisposeWatcherInstance(watcher);
        }
    }

    private void DisposeWatcherInstance(FileSystemWatcher watcher)
    {
        try { watcher.EnableRaisingEvents = false; } catch (ObjectDisposedException) { } catch (Exception) { }
        try { watcher.Changed -= OnSecretsFileEvent; } catch (ObjectDisposedException) { }
        try { watcher.Created -= OnSecretsFileEvent; } catch (ObjectDisposedException) { }
        try { watcher.Renamed -= OnSecretsFileRenamed; } catch (ObjectDisposedException) { }
        try { watcher.Dispose(); } catch (ObjectDisposedException) { }
    }
}
