using Haspra.Core.Common;

namespace Haspra.Security;

public sealed class WorkspacePathGuard(IHaspraPathProvider pathProvider) : IWorkspacePathGuard
{
    private static readonly string[] SecretPatterns =
    [
        ".git", ".env*", "*.key", "*.pem", "*.pfx", "*.p12", "*.jks", "*.kdbx",
        "id_rsa*", "id_ed25519*", ".npmrc", ".pypirc", "rclone.conf",
        "appsettings.Secrets.json", "secrets.dat", "credentials.json"
    ];

    private static readonly HashSet<string> WindowsReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    public IReadOnlyList<string> HardSecretDenylistPatterns => SecretPatterns;

    public PathGuardResult ValidateWorkspaceRootPath(string rootPath)
    {
        if (string.IsNullOrWhiteSpace(rootPath))
            return PathGuardResult.Denied(new HaspraError(HaspraErrorCodes.PathEscape, 2, "Workspace root path cannot be empty.", false));

        var trimmed = rootPath.Trim();
        if (IsUncOrDevicePrefix(trimmed))
            return PathGuardResult.Denied(new HaspraError(HaspraErrorCodes.PathEscape, 2, "UNC and extended device paths are forbidden.", false));

        if (HasWindowsAdsOrInvalidSegments(trimmed, isRootPath: true))
            return PathGuardResult.Denied(new HaspraError(HaspraErrorCodes.PathEscape, 2, "Workspace root path contains forbidden NTFS ADS, device name, or trailing dot/space.", false));

        string fullRoot;
        try { fullRoot = CanonicalizeExistingOrAncestorPath(Path.GetFullPath(trimmed)); }
        catch (Exception ex)
        {
            return PathGuardResult.Denied(new HaspraError(HaspraErrorCodes.PathEscape, 2, $"Invalid workspace root path: {ex.Message}", false));
        }

        if (IsRawDriveOrFilesystemRoot(fullRoot))
            return PathGuardResult.Denied(new HaspraError(HaspraErrorCodes.PathEscape, 2, "Raw drive root or filesystem root cannot be registered as a workspace.", false));

        if (IsProtectedSystemOrSelfDirectory(fullRoot))
            return PathGuardResult.Denied(new HaspraError(HaspraErrorCodes.PathEscape, 2, $"Workspace root '{trimmed}' points to a protected system or Haspra self-data directory.", false));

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

        var canonicalTarget = ResolveCanonicalTargetWithAncestorWalk(combined, allowNonExistentTarget);
        if (canonicalTarget is null || !IsSubPathOrEqual(canonicalRoot, canonicalTarget))
            return PathGuardResult.Denied(new HaspraError(HaspraErrorCodes.PathEscape, 2, $"Symlink or ancestor target escapes workspace root: '{relativePath}'.", false));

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
            fileName.Equals("credentials.json", StringComparison.OrdinalIgnoreCase))
            return true;

        var ext = Path.GetExtension(fileName);
        return ext.Equals(".key", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".pem", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".pfx", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".p12", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".jks", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".kdbx", StringComparison.OrdinalIgnoreCase);
    }

    public static string CanonicalizeMacOsSystemPrefix(string path)
    {
        if (!OperatingSystem.IsMacOS()) return path;
        if (path.Equals("/var", StringComparison.Ordinal) || path.StartsWith("/var/", StringComparison.Ordinal))
            return "/private" + path;
        if (path.Equals("/tmp", StringComparison.Ordinal) || path.StartsWith("/tmp/", StringComparison.Ordinal))
            return "/private" + path;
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

    private bool IsProtectedSystemOrSelfDirectory(string canonicalFullPath)
    {
        var protectedDirs = new List<string>
        {
            CanonicalizeExistingOrAncestorPath(pathProvider.DataDirectory),
            CanonicalizeExistingOrAncestorPath(pathProvider.CacheDirectory)
        };

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(home))
        {
            protectedDirs.Add(CanonicalizeExistingOrAncestorPath(Path.Combine(home, ".ssh")));
            protectedDirs.Add(CanonicalizeExistingOrAncestorPath(Path.Combine(home, ".gnupg")));
            protectedDirs.Add(CanonicalizeExistingOrAncestorPath(Path.Combine(home, ".aws")));
        }

        if (OperatingSystem.IsWindows())
        {
            protectedDirs.Add(@"C:\Windows");
            var winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (!string.IsNullOrWhiteSpace(winDir)) protectedDirs.Add(winDir);
        }
        else
        {
            protectedDirs.Add("/etc");
            protectedDirs.Add("/proc");
            protectedDirs.Add("/sys");
            protectedDirs.Add("/dev");
            protectedDirs.Add("/private/etc");
        }

        return protectedDirs.Any(dir => !string.IsNullOrWhiteSpace(dir) && IsSubPathOrEqual(dir, canonicalFullPath));
    }

    private static string CanonicalizeExistingOrAncestorPath(string fullPath)
    {
        var resolved = ResolveCanonicalTargetWithAncestorWalk(fullPath, allowNonExistentTarget: true) ?? fullPath;
        return CanonicalizeMacOsSystemPrefix(resolved);
    }

    private static string? ResolveCanonicalTargetWithAncestorWalk(string fullPath, bool allowNonExistentTarget)
    {
        var current = Path.GetFullPath(fullPath);
        var trailingSegments = new Stack<string>();

        while (!string.IsNullOrEmpty(current))
        {
            if (File.Exists(current))
            {
                var target = new FileInfo(current).ResolveLinkTarget(returnFinalTarget: true);
                var baseResolved = target is not null ? Path.GetFullPath(target.FullName) : current;
                return CombineTrailing(CanonicalizeMacOsSystemPrefix(baseResolved), trailingSegments);
            }

            if (Directory.Exists(current))
            {
                var target = new DirectoryInfo(current).ResolveLinkTarget(returnFinalTarget: true);
                var baseResolved = target is not null ? Path.GetFullPath(target.FullName) : current;
                return CombineTrailing(CanonicalizeMacOsSystemPrefix(baseResolved), trailingSegments);
            }

            try
            {
                var linkInfo = new FileInfo(current);
                if (linkInfo.LinkTarget is not null)
                {
                    var finalLink = linkInfo.ResolveLinkTarget(returnFinalTarget: true);
                    if (finalLink is not null)
                        return CombineTrailing(CanonicalizeMacOsSystemPrefix(Path.GetFullPath(finalLink.FullName)), trailingSegments);
                    return null;
                }
            }
            catch { }

            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.Ordinal)) break;
            trailingSegments.Push(Path.GetFileName(current));
            current = parent;
        }

        return allowNonExistentTarget ? CanonicalizeMacOsSystemPrefix(fullPath) : null;
    }

    private static string CombineTrailing(string basePath, Stack<string> trailing)
    {
        var result = basePath;
        while (trailing.Count > 0) result = Path.Combine(result, trailing.Pop());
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
}
