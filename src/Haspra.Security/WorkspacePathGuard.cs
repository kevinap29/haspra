using System.ComponentModel;
using System.Runtime.InteropServices;
using Haspra.Core.Common;

namespace Haspra.Security;

public sealed class WorkspacePathGuard(IHaspraPathProvider pathProvider) : IWorkspacePathGuard
{
    private const int MaxSymlinkHops = 32;

    private static readonly string[] SecretPatterns =
    [
        ".git", ".env*", "*.key", "*.pem", "*.pfx", "*.p12", "*.jks", "*.kdbx",
        "id_rsa*", "id_ed25519*", ".npmrc", ".pypirc", "rclone.conf",
        "appsettings.Secrets.json", "secrets.dat", "credentials.json",
        "oauth_creds.json", "google_accounts.json"
    ];

    private static readonly HashSet<string> WindowsReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    public IReadOnlyList<string> HardSecretDenylistPatterns => SecretPatterns;

    public PathGuardResult ValidateWorkspaceRootPath(string rootPath) =>
        ValidateWorkspaceRootPathCore(rootPath, OperatingSystem.IsWindows() ? TryGetLongPathDirect : null);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public PathGuardResult ValidateWorkspaceRootPathWithLongPathResolver(
        string rootPath,
        Func<string, string?> longPathResolver) =>
        ValidateWorkspaceRootPathCore(rootPath, longPathResolver);

    private PathGuardResult ValidateWorkspaceRootPathCore(
        string rootPath,
        Func<string, string?>? longPathResolver)
    {
        if (string.IsNullOrWhiteSpace(rootPath))
            return PathGuardResult.Denied(new HaspraError(HaspraErrorCodes.PathEscape, 2, "Workspace root path cannot be empty.", false));

        var trimmed = rootPath.Trim();
        if (IsUncOrDevicePrefix(trimmed))
            return PathGuardResult.Denied(new HaspraError(HaspraErrorCodes.PathEscape, 2, "UNC and extended device paths are forbidden.", false));

        if (HasWindowsAdsOrInvalidSegments(trimmed, isRootPath: true))
            return PathGuardResult.Denied(new HaspraError(HaspraErrorCodes.PathEscape, 2, "Workspace root path contains forbidden NTFS ADS, device name, or trailing dot/space.", false));

        string? fullRoot;
        try { fullRoot = ResolveCanonicalTargetSegmentBySegment(Path.GetFullPath(trimmed), allowNonExistentTarget: false); }
        catch (Exception ex)
        {
            return PathGuardResult.Denied(new HaspraError(HaspraErrorCodes.PathEscape, 2, $"Invalid workspace root path: {ex.Message}", false));
        }

        if (fullRoot is null)
            return PathGuardResult.Denied(new HaspraError(HaspraErrorCodes.PathEscape, 2, $"Workspace root contains a broken or cyclic symlink: '{trimmed}'.", false));

        if (longPathResolver is not null)
        {
            fullRoot = ExpandWindowsLongPathWithResolver(fullRoot, longPathResolver);
        }

        if (IsRawDriveOrFilesystemRoot(fullRoot))
            return PathGuardResult.Denied(new HaspraError(HaspraErrorCodes.PathEscape, 2, "Raw drive root or filesystem root cannot be registered as a workspace.", false));

        if (IsProtectedSystemOrSelfDirectory(fullRoot, longPathResolver))
            return PathGuardResult.Denied(new HaspraError(HaspraErrorCodes.PathEscape, 2, $"Workspace root '{trimmed}' points to or encloses a protected system or Haspra self-data directory.", false));

        return PathGuardResult.Allowed(fullRoot, ".");
    }

    public PathGuardResult ResolveAndValidatePath(string workspaceRootPath, string relativePath, bool allowNonExistentTarget = false)
    {
        var rootCheck = ValidateWorkspaceRootPath(workspaceRootPath);
        if (!rootCheck.IsAllowed) return rootCheck;

        if (string.IsNullOrWhiteSpace(relativePath))
            return PathGuardResult.Denied(new HaspraError(HaspraErrorCodes.PathEscape, 2, "Relative path cannot be empty.", false));

        var raw = relativePath;
        if (IsUncOrDevicePrefix(raw) || Path.IsPathRooted(raw) || raw.StartsWith('/') || raw.StartsWith('\\'))
            return PathGuardResult.Denied(new HaspraError(HaspraErrorCodes.PathEscape, 2, $"Absolute, UNC, or device paths are forbidden: '{relativePath}'.", false));

        foreach (var seg in raw.Split(['/', '\\'], StringSplitOptions.None))
        {
            if (seg == "..")
                return PathGuardResult.Denied(new HaspraError(HaspraErrorCodes.PathEscape, 2, $"Path traversal '..' is forbidden: '{relativePath}'.", false));
            if (string.IsNullOrEmpty(seg) || seg == ".") continue;
            if (HasForbiddenSegmentSyntax(seg))
                return PathGuardResult.Denied(new HaspraError(HaspraErrorCodes.PathEscape, 2, $"Path contains forbidden NTFS ADS, reserved device name, or trailing dot/space: '{relativePath}'.", false));
        }

        var normalizedRel = NormalizeRelativePath(raw);
        if (IsSecretPath(normalizedRel))
            return PathGuardResult.Denied(new HaspraError(HaspraErrorCodes.SecretDenied, 2, $"Access to secret or .git path is denied: '{normalizedRel}'.", false));

        var canonicalRoot = rootCheck.ResolvedFullPath!;
        var combined = Path.GetFullPath(Path.Combine(canonicalRoot, normalizedRel.Replace('/', Path.DirectorySeparatorChar)));
        if (!IsSubPathOrEqual(canonicalRoot, combined))
            return PathGuardResult.Denied(new HaspraError(HaspraErrorCodes.PathEscape, 2, $"Resolved path escapes workspace root: '{relativePath}'.", false));

        // Top-down segment-by-segment symlink/junction resolution catches intermediate directory symlinks,
        // dangling symlinks, symlink loops, and non-existent create targets under external junctions.
        var canonicalTarget = ResolveCanonicalTargetSegmentBySegment(combined, allowNonExistentTarget);
        if (canonicalTarget is null || !IsSubPathOrEqual(canonicalRoot, canonicalTarget))
            return PathGuardResult.Denied(new HaspraError(HaspraErrorCodes.PathEscape, 2, $"Symlink or ancestor target escapes workspace root: '{relativePath}'.", false));

        if (OperatingSystem.IsWindows())
        {
            canonicalRoot = TryExpandWindowsLongPath(canonicalRoot);
            canonicalTarget = TryExpandWindowsLongPath(canonicalTarget);
        }

        var finalRel = Path.GetRelativePath(canonicalRoot, canonicalTarget).Replace('\\', '/');
        if (finalRel.StartsWith("..", StringComparison.Ordinal))
            return PathGuardResult.Denied(new HaspraError(HaspraErrorCodes.PathEscape, 2, $"Canonical path escapes workspace root: '{relativePath}'.", false));

        if (finalRel != "." && IsSecretPath(finalRel))
            return PathGuardResult.Denied(new HaspraError(HaspraErrorCodes.SecretDenied, 2, $"Canonical target resolves to denied secret or .git path: '{finalRel}'.", false));

        return PathGuardResult.Allowed(canonicalTarget, finalRel == "." ? "." : finalRel);
    }

    public bool IsSecretPath(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath)) return false;

        var segments = relativePath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        foreach (var seg in segments)
        {
            if (string.Equals(seg, ".git", StringComparison.OrdinalIgnoreCase)) return true;
        }

        var fileName = segments.Length > 0 ? segments[^1] : relativePath;
        if (fileName.StartsWith(".env", StringComparison.OrdinalIgnoreCase) ||
            fileName.StartsWith("id_rsa", StringComparison.OrdinalIgnoreCase) ||
            fileName.StartsWith("id_ed25519", StringComparison.OrdinalIgnoreCase))
            return true;

        if (fileName.Equals(".npmrc", StringComparison.OrdinalIgnoreCase) ||
            fileName.Equals(".pypirc", StringComparison.OrdinalIgnoreCase) ||
            fileName.Equals("rclone.conf", StringComparison.OrdinalIgnoreCase) ||
            fileName.Equals("appsettings.Secrets.json", StringComparison.OrdinalIgnoreCase) ||
            fileName.Equals("secrets.dat", StringComparison.OrdinalIgnoreCase) ||
            fileName.Equals("credentials.json", StringComparison.OrdinalIgnoreCase) ||
            fileName.Equals("oauth_creds.json", StringComparison.OrdinalIgnoreCase) ||
            fileName.Equals("google_accounts.json", StringComparison.OrdinalIgnoreCase))
            return true;

        var ext = Path.GetExtension(fileName);
        return ext.Equals(".key", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".pem", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".pfx", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".p12", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".jks", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".kdbx", StringComparison.OrdinalIgnoreCase);
    }

    public static string CanonicalizeMacOsSystemPrefix(string path) =>
        CanonicalizeMacOsSystemPrefix(path, OperatingSystem.IsMacOS());

    public static string CanonicalizeMacOsSystemPrefix(string path, bool isMacOs)
    {
        if (!isMacOs || string.IsNullOrEmpty(path)) return path;
        if (path.Equals("/var", StringComparison.OrdinalIgnoreCase)) return "/private/var";
        if (path.StartsWith("/var/", StringComparison.OrdinalIgnoreCase)) return "/private/var/" + path[5..];
        if (path.Equals("/tmp", StringComparison.OrdinalIgnoreCase)) return "/private/tmp";
        if (path.StartsWith("/tmp/", StringComparison.OrdinalIgnoreCase)) return "/private/tmp/" + path[5..];
        return path;
    }

    private static bool IsUncOrDevicePrefix(string path) =>
        path.StartsWith(@"\\", StringComparison.Ordinal) ||
        path.StartsWith("//", StringComparison.Ordinal) ||
        path.StartsWith(@"\\?\", StringComparison.Ordinal) ||
        path.StartsWith(@"\\.\", StringComparison.Ordinal);

    private static bool HasWindowsAdsOrInvalidSegments(string path, bool isRootPath)
    {
        var segments = path.Replace('/', '\\').Split('\\', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < segments.Length; i++)
        {
            var seg = segments[i];
            if (isRootPath && i == 0 && seg.Length == 2 && char.IsLetter(seg[0]) && seg[1] == ':') continue;
            if (HasForbiddenSegmentSyntax(seg)) return true;
        }
        return false;
    }

    private static bool HasForbiddenSegmentSyntax(string segment)
    {
        if (segment.Contains(':', StringComparison.Ordinal)) return true;
        if (segment.EndsWith('.') || segment.EndsWith(' ')) return true;
        var baseName = segment.Split('.', 2)[0];
        return WindowsReservedDeviceNames.Contains(baseName);
    }

    private static bool IsRawDriveOrFilesystemRoot(string fullPath)
    {
        var root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrEmpty(root)) return false;
        var trimPath = fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var trimRoot = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return string.Equals(trimPath, trimRoot, StringComparison.OrdinalIgnoreCase);
    }

    private bool IsProtectedSystemOrSelfDirectory(string canonicalFullPath, Func<string, string?>? longPathResolver = null)
    {
        var userSensitiveDirs = new List<string>
        {
            CanonicalizeExistingOrAncestorPath(pathProvider.DataDirectory, longPathResolver),
            CanonicalizeExistingOrAncestorPath(pathProvider.CacheDirectory, longPathResolver)
        };

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(home))
        {
            userSensitiveDirs.Add(CanonicalizeExistingOrAncestorPath(Path.Combine(home, ".ssh"), longPathResolver));
            userSensitiveDirs.Add(CanonicalizeExistingOrAncestorPath(Path.Combine(home, ".gnupg"), longPathResolver));
            userSensitiveDirs.Add(CanonicalizeExistingOrAncestorPath(Path.Combine(home, ".aws"), longPathResolver));
        }

        // Bidirectional protection: workspace cannot be INSIDE a sensitive dir NOR be an ANCESTOR enclosing it
        foreach (var dir in userSensitiveDirs)
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            if (IsSubPathOrEqual(dir, canonicalFullPath) || IsSubPathOrEqual(canonicalFullPath, dir))
                return true;
        }

        var osSystemDirs = new List<string>();
        if (OperatingSystem.IsWindows())
        {
            osSystemDirs.Add(@"C:\Windows");
            var winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (!string.IsNullOrWhiteSpace(winDir)) osSystemDirs.Add(CanonicalizeExistingOrAncestorPath(winDir, longPathResolver));
        }
        else
        {
            osSystemDirs.Add("/etc");
            osSystemDirs.Add("/proc");
            osSystemDirs.Add("/sys");
            osSystemDirs.Add("/dev");
            osSystemDirs.Add("/private/etc");
        }

        return osSystemDirs.Any(dir => !string.IsNullOrWhiteSpace(dir) && IsSubPathOrEqual(dir, canonicalFullPath));
    }

    private static string CanonicalizeExistingOrAncestorPath(string fullPath, Func<string, string?>? longPathResolver = null)
    {
        var resolved = ResolveCanonicalTargetSegmentBySegment(Path.GetFullPath(fullPath), allowNonExistentTarget: true) ?? Path.GetFullPath(fullPath);
        if (longPathResolver is not null)
        {
            resolved = ExpandWindowsLongPathWithResolver(resolved, longPathResolver);
        }

        return CanonicalizeMacOsSystemPrefix(resolved);
    }

    private static string? ResolveCanonicalTargetSegmentBySegment(string fullPath, bool allowNonExistentTarget)
    {
        var current = CanonicalizeMacOsSystemPrefix(Path.GetFullPath(fullPath));
        var hops = 0;

        while (hops <= MaxSymlinkHops)
        {
            var root = Path.GetPathRoot(current);
            if (string.IsNullOrEmpty(root))
            {
                return null;
            }

            var remainder = current[root.Length..];
            var segments = remainder.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
            var walked = root;
            var restarted = false;

            for (var i = 0; i < segments.Length; i++)
            {
                var candidate = Path.Combine(walked, segments[i]);
                var linkResolution = TryResolveSingleSegmentLink(candidate);

                if (linkResolution.IsBrokenLink)
                {
                    return null;
                }

                if (linkResolution.WasLink)
                {
                    if (!linkResolution.Exists && !allowNonExistentTarget)
                    {
                        return null;
                    }

                    hops++;
                    if (hops > MaxSymlinkHops)
                    {
                        return null;
                    }

                    var resolvedBase = CanonicalizeMacOsSystemPrefix(Path.GetFullPath(linkResolution.ResolvedTarget!));
                    current = CombineRemaining(resolvedBase, segments, i + 1);
                    restarted = true;
                    break;
                }

                if (!linkResolution.Exists)
                {
                    // All existing ancestor segments have already been resolved top-down;
                    // append remaining non-existent segments safely.
                    var combined = CombineRemaining(CanonicalizeMacOsSystemPrefix(walked), segments, i);
                    return CanonicalizeMacOsSystemPrefix(combined);
                }

                walked = CanonicalizeMacOsSystemPrefix(candidate);
            }

            if (!restarted)
            {
                return CanonicalizeMacOsSystemPrefix(Path.GetFullPath(walked));
            }
        }

        return null;
    }

    private readonly record struct SegmentLinkResolution(bool Exists, bool WasLink, bool IsBrokenLink, string? ResolvedTarget);

    private static SegmentLinkResolution TryResolveSingleSegmentLink(string candidate)
    {
        try
        {
            var dirInfo = new DirectoryInfo(candidate);
            var fileInfo = new FileInfo(candidate);

            var isDir = dirInfo.Exists;
            var isFile = !isDir && fileInfo.Exists;

            // Detect symlink or NTFS junction (including dangling symlinks where Exists == false)
            string? linkTarget = null;
            if (isDir)
            {
                linkTarget = dirInfo.LinkTarget;
            }
            else if (isFile)
            {
                linkTarget = fileInfo.LinkTarget;
            }
            else
            {
                linkTarget = fileInfo.LinkTarget ?? dirInfo.LinkTarget;
            }

            var isReparsePoint = false;
            if (isDir || isFile)
            {
                isReparsePoint = (File.GetAttributes(candidate) & FileAttributes.ReparsePoint) != 0;
            }

            if (linkTarget is not null || isReparsePoint)
            {
                FileSystemInfo fsi = isDir ? dirInfo : fileInfo;
                var resolved = fsi.ResolveLinkTarget(returnFinalTarget: true);
                if (resolved is null)
                {
                    // On Windows, some non-symlink reparse points (e.g., OneDrive cloud placeholder files)
                    // have ReparsePoint set but LinkTarget == null. Only treat as broken if LinkTarget != null.
                    if (linkTarget is not null)
                    {
                        return new SegmentLinkResolution(false, true, true, null);
                    }

                    return new SegmentLinkResolution(isDir || isFile, false, false, null);
                }

                var finalFull = Path.GetFullPath(resolved.FullName);
                // If target doesn't exist, check if it's a dangling link
                if (!File.Exists(finalFull) && !Directory.Exists(finalFull) && linkTarget is not null)
                {
                    // Still return the resolved target path so caller can check if it escapes workspace root!
                    return new SegmentLinkResolution(false, true, false, finalFull);
                }

                return new SegmentLinkResolution(true, true, false, finalFull);
            }

            return new SegmentLinkResolution(isDir || isFile, false, false, null);
        }
        catch
        {
            return new SegmentLinkResolution(false, true, true, null);
        }
    }

    private static string CombineRemaining(string basePath, string[] segments, int startIndex)
    {
        var result = basePath;
        for (var j = startIndex; j < segments.Length; j++)
        {
            result = Path.Combine(result, segments[j]);
        }
        return Path.GetFullPath(result);
    }

    private static string NormalizeRelativePath(string raw)
    {
        var clean = raw.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).Where(p => p != ".").ToArray();
        return clean.Length == 0 ? "." : string.Join('/', clean);
    }

    private static bool IsSubPathOrEqual(string root, string candidate)
    {
        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var normRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var normCand = Path.GetFullPath(candidate).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return string.Equals(normRoot, normCand, comparison) ||
               normCand.StartsWith(normRoot + Path.DirectorySeparatorChar, comparison);
    }

    private static string TryExpandWindowsLongPath(string path)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(path))
        {
            return path;
        }

        return ExpandWindowsLongPathWithResolver(path, TryGetLongPathDirect);
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static string ExpandWindowsLongPathWithResolver(string path, Func<string, string?> directResolver)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return path;
        }

        var direct = directResolver(path);
        if (!string.IsNullOrEmpty(direct))
        {
            return direct;
        }

        // Non-existent target (e.g. GIT~1\hooks\pre-commit on allowNonExistentTarget: true):
        // walk up parent directories collecting tail segments until an existing ancestor expands cleanly.
        var tailSegments = new Stack<string>();
        var current = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        while (!string.IsNullOrEmpty(current))
        {
            var fileName = Path.GetFileName(current);
            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || string.IsNullOrEmpty(fileName))
            {
                break;
            }

            tailSegments.Push(fileName);

            var expandedParent = directResolver(parent);
            if (!string.IsNullOrEmpty(expandedParent))
            {
                var rebuilt = expandedParent;
                while (tailSegments.Count > 0)
                {
                    rebuilt = Path.Combine(rebuilt, tailSegments.Pop());
                }

                return rebuilt;
            }

            current = parent;
        }

        return path;
    }

    private static string? TryGetLongPathDirect(string path)
    {
        try
        {
            var buffer = new char[1024];
            var len = GetLongPathNameW(path, buffer, (uint)buffer.Length);
            if (len == 0)
            {
                return null;
            }

            if (len >= buffer.Length)
            {
                buffer = new char[len];
                len = GetLongPathNameW(path, buffer, len);
                if (len == 0 || len >= buffer.Length)
                {
                    return null;
                }
            }

            return new string(buffer, 0, (int)len);
        }
        catch
        {
            return null;
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetLongPathNameW(string lpszShortPath, [Out] char[] lpszLongPath, uint cchBuffer);
}
