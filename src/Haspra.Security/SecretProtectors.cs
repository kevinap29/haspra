using System.Runtime.Versioning;
using System.Security.Cryptography;
using Haspra.Core.Common;

namespace Haspra.Security;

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
            File.Move(tempPath, path, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            throw;
        }
    }

    public async Task<byte[]?> ReadProtectedFileAsync(string path, CancellationToken ct = default)
    {
        if (!File.Exists(path)) return null;
        var raw = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
        return Unprotect(raw);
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
            File.Move(tempPath, path, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            throw;
        }
    }

    public async Task<byte[]?> ReadProtectedFileAsync(string path, CancellationToken ct = default)
    {
        if (!File.Exists(path)) return null;
        return await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
    }
}
