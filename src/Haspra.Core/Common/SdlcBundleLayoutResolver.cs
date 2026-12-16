namespace Haspra.Core.Common;

public sealed record SdlcBundleValidationResult(
    bool IsConfigured,
    string? ResolvedRootPath,
    bool DirectoryExists,
    string? GuardrailsScriptPath,
    string? VerifyGateScriptPath);

public static class SdlcBundleLayoutResolver
{
    private const int MaxSymlinkHops = 32;
    private const string MonorepoPrefix = "plugins/antigravity-sdlc";
    private const string InstalledAntigravityPrefix = "config/plugins/antigravity-sdlc";

    public static string? NormalizeBundleRoot(string? rawPath, string? homeDirectoryOverride = null)
    {
        if (string.IsNullOrWhiteSpace(rawPath) || rawPath.Any(char.IsControl))
        {
            return null;
        }

        var trimmed = rawPath.Trim();

        if (trimmed == "~")
        {
            var home = ResolveHomeDirectory(homeDirectoryOverride);
            if (string.IsNullOrWhiteSpace(home))
            {
                return null;
            }

            return TryGetFullPath(home);
        }

        if (trimmed.StartsWith("~/", StringComparison.Ordinal) ||
            trimmed.StartsWith("~\\", StringComparison.Ordinal))
        {
            var home = ResolveHomeDirectory(homeDirectoryOverride);
            if (string.IsNullOrWhiteSpace(home))
            {
                return null;
            }

            var fullHome = TryGetFullPath(home);
            if (fullHome is null)
            {
                return null;
            }

            var remainder = trimmed[2..];
            var segments = remainder.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
            var combined = fullHome;
            foreach (var segment in segments)
            {
                if (segment == ".." ||
                    Path.IsPathRooted(segment) ||
                    segment.Contains(':', StringComparison.Ordinal))
                {
                    return null;
                }

                combined = Path.Combine(combined, segment);
            }

            var fullExpanded = TryGetFullPath(combined);
            if (fullExpanded is null || !IsPathWithinOrEqual(fullHome, fullExpanded))
            {
                return null;
            }

            return fullExpanded;
        }

        // Never expand ~otheruser/...; leave untouched.
        return TryGetFullPath(trimmed);
    }

    public static IReadOnlyList<string> BuildRelativeCandidates(string subdir, string relativeFile)
    {
        var cleanSubdir = subdir.Replace('\\', '/').Trim('/');
        var cleanFile = relativeFile.Replace('\\', '/').Trim('/');

        return
        [
            $"{cleanSubdir}/{cleanFile}",
            $"{MonorepoPrefix}/{cleanSubdir}/{cleanFile}",
            $"{InstalledAntigravityPrefix}/{cleanSubdir}/{cleanFile}"
        ];
    }

    public static IReadOnlyList<string> BuildContextCandidates(string category, string cleanName) =>
        category.Trim().ToLowerInvariant() switch
        {
            "agent" => BuildRelativeCandidates("agents", $"{cleanName}.md"),
            "rule" => BuildRelativeCandidates("rules", $"{cleanName}.md"),
            "skill" => BuildRelativeCandidates("skills", $"{cleanName}/SKILL.md"),
            _ => []
        };

    public static string? ResolveScriptPath(
        string? bundleRoot,
        string subdir,
        string fileName,
        string? homeDirectoryOverride = null)
    {
        var normalizedRoot = NormalizeBundleRoot(bundleRoot, homeDirectoryOverride);
        if (string.IsNullOrWhiteSpace(normalizedRoot) || !Directory.Exists(normalizedRoot))
        {
            return null;
        }

        var canonicalRoot = ResolveCanonicalPath(normalizedRoot);
        if (canonicalRoot is null || !Directory.Exists(canonicalRoot))
        {
            return null;
        }

        foreach (var candidate in BuildRelativeCandidates(subdir, fileName))
        {
            var segments = candidate.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0 || segments.Any(IsUnsafeRelativeSegment))
            {
                return null;
            }

            var logicalFullPath = normalizedRoot;
            foreach (var segment in segments)
            {
                logicalFullPath = Path.Combine(logicalFullPath, segment);
            }

            var containment = ResolveContainedFileUnderRoot(canonicalRoot, segments);
            if (containment.Outcome == ContainedFileOutcome.SecurityViolation)
            {
                // Fail-closed on any broken/dangling/cyclic symlink or symlink escaping bundle root.
                return null;
            }

            if (containment.Outcome == ContainedFileOutcome.Found)
            {
                return containment.HadInternalLink
                    ? containment.CanonicalFilePath
                    : logicalFullPath;
            }
        }

        return null;
    }

    public static SdlcBundleValidationResult ValidateBundle(
        string? bundleRoot,
        string? homeDirectoryOverride = null)
    {
        if (string.IsNullOrWhiteSpace(bundleRoot))
        {
            return new SdlcBundleValidationResult(
                IsConfigured: false,
                ResolvedRootPath: null,
                DirectoryExists: false,
                GuardrailsScriptPath: null,
                VerifyGateScriptPath: null);
        }

        var resolvedRoot = NormalizeBundleRoot(bundleRoot, homeDirectoryOverride);
        if (string.IsNullOrWhiteSpace(resolvedRoot) || !Directory.Exists(resolvedRoot))
        {
            return new SdlcBundleValidationResult(
                IsConfigured: true,
                ResolvedRootPath: resolvedRoot,
                DirectoryExists: false,
                GuardrailsScriptPath: null,
                VerifyGateScriptPath: null);
        }

        var guardrailsPath = ResolveScriptPath(resolvedRoot, "hooks", "sdlc-guardrails.mjs", homeDirectoryOverride);
        var verifyGatePath = ResolveScriptPath(resolvedRoot, "scripts", "verify-gate.mjs", homeDirectoryOverride);

        return new SdlcBundleValidationResult(
            IsConfigured: true,
            ResolvedRootPath: resolvedRoot,
            DirectoryExists: true,
            GuardrailsScriptPath: guardrailsPath,
            VerifyGateScriptPath: verifyGatePath);
    }

    public static string? DetectDefaultGeminiBundlePath(string? homeDirectoryOverride = null)
    {
        var validation = ValidateBundle("~/.gemini", homeDirectoryOverride);
        return validation.GuardrailsScriptPath is not null ? "~/.gemini" : null;
    }

    private enum ContainedFileOutcome
    {
        NotFound,
        Found,
        SecurityViolation
    }

    private readonly record struct ContainedFileResult(
        ContainedFileOutcome Outcome,
        string? CanonicalFilePath,
        bool HadInternalLink);

    private readonly record struct SegmentLinkInfo(
        bool Exists,
        bool WasLink,
        bool IsBrokenLink,
        string? ResolvedTarget);

    private static ContainedFileResult ResolveContainedFileUnderRoot(string canonicalRoot, string[] relativeSegments)
    {
        var currentBase = canonicalRoot;
        var remaining = relativeSegments;
        var hops = 0;
        var hadInternalLink = false;

        while (hops <= MaxSymlinkHops)
        {
            var walked = currentBase;
            var restarted = false;

            for (var i = 0; i < remaining.Length; i++)
            {
                var step = Path.Combine(walked, remaining[i]);
                var linkInfo = InspectSegmentLink(step);

                if (linkInfo.IsBrokenLink)
                {
                    return new ContainedFileResult(ContainedFileOutcome.SecurityViolation, null, hadInternalLink);
                }

                if (linkInfo.WasLink)
                {
                    hadInternalLink = true;
                    if (!linkInfo.Exists || string.IsNullOrWhiteSpace(linkInfo.ResolvedTarget))
                    {
                        return new ContainedFileResult(ContainedFileOutcome.SecurityViolation, null, true);
                    }

                    hops++;
                    if (hops > MaxSymlinkHops)
                    {
                        return new ContainedFileResult(ContainedFileOutcome.SecurityViolation, null, true);
                    }

                    var resolvedTarget = ResolveCanonicalPath(linkInfo.ResolvedTarget);
                    if (resolvedTarget is null || !IsPathWithinOrEqual(canonicalRoot, resolvedTarget))
                    {
                        return new ContainedFileResult(ContainedFileOutcome.SecurityViolation, null, true);
                    }

                    if (i == remaining.Length - 1)
                    {
                        return File.Exists(resolvedTarget)
                            ? new ContainedFileResult(ContainedFileOutcome.Found, resolvedTarget, true)
                            : new ContainedFileResult(ContainedFileOutcome.SecurityViolation, null, true);
                    }

                    currentBase = resolvedTarget;
                    remaining = remaining[(i + 1)..];
                    restarted = true;
                    break;
                }

                if (!linkInfo.Exists)
                {
                    return new ContainedFileResult(ContainedFileOutcome.NotFound, null, hadInternalLink);
                }

                walked = step;
            }

            if (!restarted)
            {
                var finalCanonical = CanonicalizeMacOsSystemPrefix(Path.GetFullPath(walked));
                if (!IsPathWithinOrEqual(canonicalRoot, finalCanonical))
                {
                    return new ContainedFileResult(ContainedFileOutcome.SecurityViolation, null, hadInternalLink);
                }

                return File.Exists(finalCanonical)
                    ? new ContainedFileResult(ContainedFileOutcome.Found, finalCanonical, hadInternalLink)
                    : new ContainedFileResult(ContainedFileOutcome.NotFound, null, hadInternalLink);
            }
        }

        return new ContainedFileResult(ContainedFileOutcome.SecurityViolation, null, hadInternalLink);
    }

    private static string? ResolveCanonicalPath(string fullPath)
    {
        var current = TryGetFullPath(fullPath);
        if (current is null)
        {
            return null;
        }

        current = CanonicalizeMacOsSystemPrefix(current);
        var hops = 0;

        while (hops <= MaxSymlinkHops)
        {
            var root = Path.GetPathRoot(current);
            if (string.IsNullOrEmpty(root))
            {
                return null;
            }

            var remainder = current[root.Length..];
            var segments = remainder.Split(
                [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                StringSplitOptions.RemoveEmptyEntries);

            var walked = root;
            var restarted = false;

            for (var i = 0; i < segments.Length; i++)
            {
                var candidate = Path.Combine(walked, segments[i]);
                var linkInfo = InspectSegmentLink(candidate);

                if (linkInfo.IsBrokenLink)
                {
                    return null;
                }

                if (linkInfo.WasLink)
                {
                    if (!linkInfo.Exists || string.IsNullOrWhiteSpace(linkInfo.ResolvedTarget))
                    {
                        return null;
                    }

                    hops++;
                    if (hops > MaxSymlinkHops)
                    {
                        return null;
                    }

                    var resolvedBase = TryGetFullPath(linkInfo.ResolvedTarget);
                    if (resolvedBase is null)
                    {
                        return null;
                    }

                    resolvedBase = CanonicalizeMacOsSystemPrefix(resolvedBase);
                    var rebuilt = resolvedBase;
                    for (var j = i + 1; j < segments.Length; j++)
                    {
                        rebuilt = Path.Combine(rebuilt, segments[j]);
                    }

                    current = TryGetFullPath(rebuilt);
                    if (current is null)
                    {
                        return null;
                    }

                    current = CanonicalizeMacOsSystemPrefix(current);
                    restarted = true;
                    break;
                }

                if (!linkInfo.Exists)
                {
                    return null;
                }

                walked = CanonicalizeMacOsSystemPrefix(candidate);
            }

            if (!restarted)
            {
                var finalPath = TryGetFullPath(walked);
                return finalPath is null ? null : CanonicalizeMacOsSystemPrefix(finalPath);
            }
        }

        return null;
    }

    private static SegmentLinkInfo InspectSegmentLink(string candidate)
    {
        try
        {
            var dirInfo = new DirectoryInfo(candidate);
            var fileInfo = new FileInfo(candidate);

            var isDir = dirInfo.Exists;
            var isFile = !isDir && fileInfo.Exists;

            string? linkTarget = isDir
                ? dirInfo.LinkTarget
                : isFile
                    ? fileInfo.LinkTarget
                    : (fileInfo.LinkTarget ?? dirInfo.LinkTarget);

            var isReparsePoint = (isDir || isFile) &&
                (File.GetAttributes(candidate) & FileAttributes.ReparsePoint) != 0;

            if (linkTarget is not null || isReparsePoint)
            {
                FileSystemInfo fsi = isDir ? dirInfo : fileInfo;
                var resolved = fsi.ResolveLinkTarget(returnFinalTarget: true);
                if (resolved is null)
                {
                    if (linkTarget is not null)
                    {
                        return new SegmentLinkInfo(false, true, true, null);
                    }

                    // Non-symlink reparse point (e.g., Windows OneDrive placeholder)
                    return new SegmentLinkInfo(isDir || isFile, false, false, null);
                }

                var finalFull = TryGetFullPath(resolved.FullName);
                if (finalFull is null)
                {
                    return new SegmentLinkInfo(false, true, true, null);
                }

                var targetExists = File.Exists(finalFull) || Directory.Exists(finalFull);
                return new SegmentLinkInfo(targetExists, true, false, finalFull);
            }

            return new SegmentLinkInfo(isDir || isFile, false, false, null);
        }
        catch
        {
            return new SegmentLinkInfo(false, true, true, null);
        }
    }

    private static bool IsUnsafeRelativeSegment(string segment) =>
        segment == ".." ||
        Path.IsPathRooted(segment) ||
        segment.Contains(':', StringComparison.Ordinal) ||
        segment.Any(char.IsControl);

    private static bool IsPathWithinOrEqual(string root, string candidate)
    {
        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        var normRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var normCand = Path.GetFullPath(candidate).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        if (string.Equals(normRoot, normCand, comparison))
        {
            return true;
        }

        var prefix = normRoot.Length == 0
            ? Path.DirectorySeparatorChar.ToString()
            : normRoot + Path.DirectorySeparatorChar;

        return normCand.StartsWith(prefix, comparison);
    }

    private static string CanonicalizeMacOsSystemPrefix(string path)
    {
        if (!OperatingSystem.IsMacOS() || string.IsNullOrEmpty(path))
        {
            return path;
        }

        if (path.Equals("/var", StringComparison.OrdinalIgnoreCase)) return "/private/var";
        if (path.StartsWith("/var/", StringComparison.OrdinalIgnoreCase)) return "/private/var/" + path[5..];
        if (path.Equals("/tmp", StringComparison.OrdinalIgnoreCase)) return "/private/tmp";
        if (path.StartsWith("/tmp/", StringComparison.OrdinalIgnoreCase)) return "/private/tmp/" + path[5..];
        return path;
    }

    private static string? TryGetFullPath(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static string? ResolveHomeDirectory(string? homeDirectoryOverride)
    {
        if (!string.IsNullOrWhiteSpace(homeDirectoryOverride))
        {
            return homeDirectoryOverride.Trim();
        }

        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(userProfile))
        {
            return userProfile;
        }

        var unixHome = Environment.GetEnvironmentVariable("HOME");
        if (!string.IsNullOrWhiteSpace(unixHome))
        {
            return unixHome;
        }

        var winProfile = Environment.GetEnvironmentVariable("USERPROFILE");
        return !string.IsNullOrWhiteSpace(winProfile) ? winProfile : null;
    }
}
