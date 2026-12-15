using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Haspra.Core.Common;
using Microsoft.Extensions.Options;

namespace Haspra.Host.Cli;

public static class CliCommandHandler
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static async Task<bool> EnsureDefaultConfigFileAsync(
        IHaspraPathProvider pathProvider,
        CancellationToken ct = default)
    {
        pathProvider.EnsureDirectoriesExist();
        if (File.Exists(pathProvider.ConfigFilePath))
        {
            return false;
        }

        // Flat config.json format matching Haspra Specification.md §5
        var json = JsonSerializer.Serialize(new HaspraOptions(), JsonOptions);
        var tempPath = $"{pathProvider.ConfigFilePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllTextAsync(tempPath, json, new UTF8Encoding(false), ct).ConfigureAwait(false);
            if (!OperatingSystem.IsWindows())
            {
                try { File.SetUnixFileMode(tempPath, UnixFileMode.UserRead | UnixFileMode.UserWrite); } catch { }
            }
            File.Move(tempPath, pathProvider.ConfigFilePath, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            throw;
        }

        return true;
    }

    public static async Task<int?> TryHandleAsync(
        string[] args,
        IHaspraPathProvider pathProvider,
        IBearerTokenAuthService authService,
        IWorkspacePathGuard pathGuard,
        IOptions<HaspraOptions> options,
        CancellationToken ct = default,
        TextWriter? stdout = null,
        TextWriter? stderr = null)
    {
        if (args.Length == 0) return null;

        var outWriter = stdout ?? Console.Out;
        var errWriter = stderr ?? Console.Error;

        var cmd = args[0].Trim().ToLowerInvariant();
        if (cmd == "init")
        {
            var created = await EnsureDefaultConfigFileAsync(pathProvider, ct).ConfigureAwait(false);
            outWriter.WriteLine(created
                ? $"Created default config at: {pathProvider.ConfigFilePath}"
                : $"Config already exists at: {pathProvider.ConfigFilePath}");

            var bootstrap = await authService.EnsureInitializedAsync(ct).ConfigureAwait(false);
            PrintBootstrapSecretsIfCreated(bootstrap, outWriter);
            return 0;
        }

        if (cmd == "check-config")
        {
            var failures = new List<string>();
            HaspraOptions opts;
            try
            {
                opts = options.Value;
            }
            catch (OptionsValidationException ex)
            {
                errWriter.WriteLine("Configuration validation failed:");
                foreach (var failure in ex.Failures) errWriter.WriteLine($"  - {failure}");
                return 1;
            }

            var result = new HaspraOptionsValidator().Validate(null, opts);
            if (result.Failed && result.Failures is not null)
            {
                failures.AddRange(result.Failures);
            }

            foreach (var ws in opts.Workspaces)
            {
                if (string.IsNullOrWhiteSpace(ws.RootPath)) continue;

                var guard = pathGuard.ValidateWorkspaceRootPath(ws.RootPath);
                if (!guard.IsAllowed)
                {
                    failures.Add($"Workspace '{ws.Alias}' root path rejected ({guard.Error?.ErrorCode}): {guard.Error?.Message}");
                    continue;
                }

                if (!Directory.Exists(ws.RootPath))
                {
                    failures.Add($"Workspace '{ws.Alias}' root path does not exist on disk: '{ws.RootPath}'.");
                }
            }

            if (!string.IsNullOrWhiteSpace(opts.SdlcBundlePath))
            {
                if (!Directory.Exists(opts.SdlcBundlePath))
                {
                    failures.Add($"SdlcBundlePath directory does not exist: '{opts.SdlcBundlePath}'.");
                }
                else if (!await IsNodeRuntimeAvailableAsync(ct).ConfigureAwait(false))
                {
                    failures.Add("SdlcBundlePath is configured, but 'node --version' failed or Node.js runtime was not found in PATH.");
                }
            }

            if (failures.Count > 0)
            {
                errWriter.WriteLine("Configuration validation failed:");
                foreach (var failure in failures) errWriter.WriteLine($"  - {failure}");
                return 1;
            }

            outWriter.WriteLine("Configuration is valid.");
            return 0;
        }

        if (cmd == "token")
        {
            if (args.Length < 2 || !string.Equals(args[1].Trim(), "rotate", StringComparison.OrdinalIgnoreCase))
            {
                errWriter.WriteLine("Usage: haspra token rotate --mode grace_10m|revoke_now");
                return 1;
            }

            string? mode = null;
            for (var i = 2; i < args.Length; i++)
            {
                var arg = args[i].Trim();
                if (string.Equals(arg, "--mode", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    mode = args[++i].Trim().ToLowerInvariant();
                }
                else if (arg.StartsWith("--mode=", StringComparison.OrdinalIgnoreCase))
                {
                    mode = arg["--mode=".Length..].Trim().ToLowerInvariant();
                }
            }

            if (mode is not ("grace_10m" or "revoke_now"))
            {
                errWriter.WriteLine("Invalid or missing --mode. Usage: haspra token rotate --mode grace_10m|revoke_now");
                return 1;
            }

            var rotated = await authService.RotateStaticTokenAsync(mode, ct).ConfigureAwait(false);
            outWriter.WriteLine("============================================================");
            outWriter.WriteLine("HASPRA STATIC TOKEN ROTATED (SHOWN ONCE - SAVE SECURELY!)");
            outWriter.WriteLine("============================================================");
            outWriter.WriteLine($"Mode              : {mode}");
            outWriter.WriteLine($"Static Bearer PAT : {rotated.PlaintextToken}");
            outWriter.WriteLine($"Fingerprint       : {rotated.TokenStatus.ActiveFingerprint}");
            if (rotated.TokenStatus.PreviousExpiresUtc.HasValue)
            {
                outWriter.WriteLine($"Previous Expires  : {rotated.TokenStatus.PreviousExpiresUtc.Value:O}");
            }
            outWriter.WriteLine("============================================================");
            return 0;
        }

        return null;
    }

    public static void PrintBootstrapSecretsIfCreated(SecretBootstrapResult bootstrap, TextWriter? stdout = null)
    {
        if (!bootstrap.WasCreated) return;
        var outWriter = stdout ?? Console.Out;
        outWriter.WriteLine("============================================================");
        outWriter.WriteLine("HASPRA FIRST-RUN CREDENTIALS (SHOWN ONCE — SAVE SECURELY!)");
        outWriter.WriteLine("============================================================");
        outWriter.WriteLine($"OAuth Client ID     : {bootstrap.OAuthClientId}");
        outWriter.WriteLine($"OAuth Client Secret : {bootstrap.PlaintextOAuthClientSecret}");
        outWriter.WriteLine($"Static Bearer PAT   : {bootstrap.PlaintextStaticPat}");
        outWriter.WriteLine("============================================================");
    }

    private static async Task<bool> IsNodeRuntimeAvailableAsync(CancellationToken ct)
    {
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

            using var proc = Process.Start(psi);
            if (proc is null) return false;
            proc.StandardInput.Close();

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));

            await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }
}
