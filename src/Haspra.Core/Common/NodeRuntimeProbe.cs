using System.Diagnostics;

namespace Haspra.Core.Common;

public static class NodeRuntimeProbe
{
    public static async Task<bool> IsNodeAvailableAsync(
        CancellationToken ct = default,
        int timeoutSeconds = 5)
    {
        ct.ThrowIfCancellationRequested();

        Process? proc = null;
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "node",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("--version");

            proc = Process.Start(psi);
            if (proc is null)
            {
                return false;
            }

            try { proc.StandardInput.Close(); } catch { }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 1, 30)));

            await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            return proc.ExitCode == 0;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            TryKillProcessTree(proc);
            throw;
        }
        catch
        {
            TryKillProcessTree(proc);
            return false;
        }
        finally
        {
            proc?.Dispose();
        }
    }

    private static void TryKillProcessTree(Process? proc)
    {
        if (proc is null)
        {
            return;
        }

        try
        {
            if (!proc.HasExited)
            {
                proc.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Best-effort cleanup for timed-out/cancelled probe process.
        }
    }
}
