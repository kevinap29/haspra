using Haspra.Core.Common;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Haspra.Host.Services;

public sealed class SecretsFileWatcherHostedService(
    IHaspraPathProvider pathProvider,
    IBearerTokenAuthService authService,
    IHaspraEventBroadcaster broadcaster,
    ILogger<SecretsFileWatcherHostedService> logger) : IHostedService, IDisposable
{
    private FileSystemWatcher? _watcher;
    private readonly SemaphoreSlim _reloadGate = new(1, 1);
    private CancellationTokenSource? _shutdownCts;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _shutdownCts = new CancellationTokenSource();
        try
        {
            pathProvider.EnsureDirectoriesExist();
            var dir = Path.GetDirectoryName(pathProvider.SecretsFilePath);
            var fileName = Path.GetFileName(pathProvider.SecretsFilePath);

            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir) && !string.IsNullOrWhiteSpace(fileName))
            {
                _watcher = new FileSystemWatcher(dir)
                {
                    Filter = "*",
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime,
                    IncludeSubdirectories = false,
                    EnableRaisingEvents = true
                };

                _watcher.Changed += OnSecretsFileEvent;
                _watcher.Created += OnSecretsFileEvent;
                _watcher.Renamed += OnSecretsFileRenamed;
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Unable to start FileSystemWatcher for secrets.dat; on-demand reload remains active.");
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        DisposeWatcher();
        try { _shutdownCts?.Cancel(); } catch { }
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        DisposeWatcher();
        _shutdownCts?.Dispose();
        _reloadGate.Dispose();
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

    private async Task TriggerReloadAndBroadcastAsync()
    {
        var ct = _shutdownCts?.Token ?? CancellationToken.None;
        if (ct.IsCancellationRequested) return;

        if (!await _reloadGate.WaitAsync(0, ct).ConfigureAwait(false))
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
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to hot-reload secrets.dat from FileSystemWatcher notification.");
        }
        finally
        {
            _reloadGate.Release();
        }
    }

    private void DisposeWatcher()
    {
        if (_watcher is not null)
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Changed -= OnSecretsFileEvent;
            _watcher.Created -= OnSecretsFileEvent;
            _watcher.Renamed -= OnSecretsFileRenamed;
            _watcher.Dispose();
            _watcher = null;
        }
    }
}
