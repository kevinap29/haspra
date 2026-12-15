using System.Runtime.Versioning;
using System.Security.Cryptography;
using Haspra.Core.Common;

namespace Haspra.Security;

internal static class ProtectedFileIoHelper
{
    private const int MaxAttempts = 8;

    public static async Task MoveOverwriteWithRetryAsync(string tempPath, string destPath, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(tempPath, destPath, overwrite: true);
                return;
            }
            catch (Exception ex) when ((ex is UnauthorizedAccessException or IOException) && attempt < MaxAttempts && File.Exists(tempPath))
            {
                await Task.Delay(attempt * 15, ct).ConfigureAwait(false);
            }
        }
    }

    public static async Task<byte[]?> ReadAllBytesSharedAsync(string path, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            if (!File.Exists(path)) return null;
            try
            {
                await using var fs = new FileStream(
                    path,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete,
                    bufferSize: 4096,
                    useAsync: true);
                using var ms = new MemoryStream(fs.CanSeek ? (int)Math.Min(fs.Length, int.MaxValue) : 4096);
                await fs.CopyToAsync(ms, ct).ConfigureAwait(false);
                return ms.ToArray();
            }
            catch (FileNotFoundException)
            {
                return null;
            }
            catch (Exception ex) when ((ex is UnauthorizedAccessException or IOException) && attempt < MaxAttempts)
            {
                await Task.Delay(attempt * 15, ct).ConfigureAwait(false);
            }
        }
    }
}

[SupportedOSPlatform("windows")]
public sealed class WindowsDpapiSecretProtector : ISecretProtector
{
    private static readonly byte[] Entropy = "Haspra.Secrets.v1"u8.ToArray();

    public string StorageKind => "Windows DPAPI (CurrentUser)";

    public byte[] Protect(byte[] plaintext) =>
        ProtectedData.Protect(plaintext, Entropy, DataProtectionScope.CurrentUser);

    public byte[] Unprotect(byte[] protectedBytes) =>
        ProtectedData.Unprotect(protectedBytes, Entropy, DataProtectionScope.CurrentUser);

    public async Task WriteProtectedFileAsync(string path, byte[] plaintext, CancellationToken ct = default)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);

        var encrypted = Protect(plaintext);
        var tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllBytesAsync(tempPath, encrypted, ct).ConfigureAwait(false);
            await ProtectedFileIoHelper.MoveOverwriteWithRetryAsync(tempPath, path, ct).ConfigureAwait(false);
        }
        catch
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            throw;
        }
    }

    public async Task<byte[]?> ReadProtectedFileAsync(string path, CancellationToken ct = default)
    {
        var raw = await ProtectedFileIoHelper.ReadAllBytesSharedAsync(path, ct).ConfigureAwait(false);
        return raw is null ? null : Unprotect(raw);
    }
}

public sealed class UnixFileModeSecretProtector : ISecretProtector
{
    public string StorageKind => OperatingSystem.IsMacOS()
        ? "macOS File Mode 0600"
        : "Linux File Mode 0600";

    public byte[] Protect(byte[] plaintext) => plaintext;
    public byte[] Unprotect(byte[] protectedBytes) => protectedBytes;

    public async Task WriteProtectedFileAsync(string path, byte[] plaintext, CancellationToken ct = default)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
            if (!OperatingSystem.IsWindows())
            {
                try { File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); } catch { }
            }
        }

        var tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllBytesAsync(tempPath, plaintext, ct).ConfigureAwait(false);
            if (!OperatingSystem.IsWindows())
            {
                try { File.SetUnixFileMode(tempPath, UnixFileMode.UserRead | UnixFileMode.UserWrite); } catch { }
            }
            await ProtectedFileIoHelper.MoveOverwriteWithRetryAsync(tempPath, path, ct).ConfigureAwait(false);
        }
        catch
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            throw;
        }
    }

    public Task<byte[]?> ReadProtectedFileAsync(string path, CancellationToken ct = default) =>
        ProtectedFileIoHelper.ReadAllBytesSharedAsync(path, ct);
}
