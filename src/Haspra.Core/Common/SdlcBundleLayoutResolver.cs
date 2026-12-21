namespace Haspra.Core.Common;

public sealed record SdlcBundleValidationResult(
    bool IsConfigured,
    string? ResolvedRootPath,
    bool DirectoryExists,
    string? GuardrailsScriptPath,
    string? VerifyGateScriptPath);

public sealed record SdlcContextDirectoriesResult(
    bool HasAgentsDir,
    bool HasRulesDir,
    bool HasSkillsDir);

public sealed record SdlcContextCatalogResult(
    bool BundleExists,
    IReadOnlyList<string> Agents,
    IReadOnlyList<string> Rules,
    IReadOnlyList<string> Skills,
    bool HasVerifyGate);

public sealed record SdlcBundleInputValidation(
    bool IsValid,
    string Status,
    string? CleanedInput,
    string? NormalizedStoredPath,
    string? ResolvedRootPath,
    bool DirectoryExists,
    bool HasGuardrailsScript,
    bool HasVerifyGateScript,
    string? Warning = null,
    string? Error = null);

public static class SdlcBundleLayoutResolver
{
    private const int MaxSymlinkHops = 32;
    private const string MonorepoPrefix = "plugins/antigravity-sdlc";
    private const string InstalledAntigravityPrefix = "config/plugins/antigravity-sdlc";

    private static readonly string[] AgentCandidateDirs =
    [
        "agents",
        $"{MonorepoPrefix}/agents",
        $"{InstalledAntigravityPrefix}/agents",
        "config/agents",
        "antigravity/agents"
    ];

    private static readonly string[] RuleCandidateDirs =
    [
        "rules",
        $"{MonorepoPrefix}/rules",
        $"{InstalledAntigravityPrefix}/rules"
    ];

    private static readonly string[] SkillCandidateDirs =
    [
        "skills",
        $"{MonorepoPrefix}/skills",
        $"{InstalledAntigravityPrefix}/skills"
    ];

    public static bool IsUncOrDevicePrefix(string path) =>
        path.Length >= 2 &&
        (path[0] is '\\' or '/') &&
        (path[1] is '\\' or '/');

    public static bool IsPortableTildePath(string path) =>
        path == "~" ||
        path.StartsWith("~/", StringComparison.Ordinal) ||
        path.StartsWith("~\\", StringComparison.Ordinal);

    public static string StripSurroundingQuotes(string value)
    {
        if (value.Length >= 2 &&
            ((value[0] == '"' && value[^1] == '"') || (value[0] == '\'' && value[^1] == '\'')))
        {
            return value[1..^1].Trim();
        }

        return value;
    }

    public static string? NormalizeBundleRoot(string? rawPath, string? homeDirectoryOverride = null)
    {
        if (string.IsNullOrWhiteSpace(rawPath) || rawPath.Any(char.IsControl))
        {
            return null;
        }

        var trimmed = rawPath.Trim();
        if (IsUncOrDevicePrefix(trimmed))
        {
            return null;
        }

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
            "agent" =>
            [
                .. BuildRelativeCandidates("agents", $"{cleanName}.md"),
                $"config/agents/{cleanName}.md",
                $"antigravity/agents/{cleanName}.md"
            ],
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

            var containment = ResolveContainedEntryUnderRoot(canonicalRoot, segments, expectDirectory: false);
            if (containment.Outcome == ContainedEntryOutcome.SecurityViolation)
            {
                // Fail-closed on any broken/dangling/cyclic symlink or symlink escaping bundle root.
                return null;
            }

            if (containment.Outcome == ContainedEntryOutcome.Found)
            {
                return containment.HadInternalLink
                    ? containment.CanonicalPath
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

    public static SdlcBundleInputValidation ValidateBundleInput(
        string? rawPath,
        bool allowRelativePaths,
        string? homeDirectoryOverride = null)
    {
        var cleaned = StripSurroundingQuotes((rawPath ?? string.Empty).Trim());
        if (string.IsNullOrEmpty(cleaned) || string.Equals(cleaned, "none", StringComparison.OrdinalIgnoreCase))
        {
            return new SdlcBundleInputValidation(
                IsValid: true,
                Status: "SilentSkip",
                CleanedInput: null,
                NormalizedStoredPath: null,
                ResolvedRootPath: null,
                DirectoryExists: false,
                HasGuardrailsScript: false,
                HasVerifyGateScript: false);
        }

        if (cleaned.Any(char.IsControl))
        {
            return new SdlcBundleInputValidation(
                IsValid: false,
                Status: "InvalidPath",
                CleanedInput: cleaned,
                NormalizedStoredPath: null,
                ResolvedRootPath: null,
                DirectoryExists: false,
                HasGuardrailsScript: false,
                HasVerifyGateScript: false,
                Error: "SDLC bundle path cannot contain control characters.");
        }

        if (IsUncOrDevicePrefix(cleaned))
        {
            return new SdlcBundleInputValidation(
                IsValid: false,
                Status: "InvalidPath",
                CleanedInput: cleaned,
                NormalizedStoredPath: null,
                ResolvedRootPath: null,
                DirectoryExists: false,
                HasGuardrailsScript: false,
                HasVerifyGateScript: false,
                Error: "UNC and extended device paths are forbidden for SDLC bundle path.");
        }

        var isPortableTilde = IsPortableTildePath(cleaned);
        if (!allowRelativePaths && !isPortableTilde && !Path.IsPathFullyQualified(cleaned))
        {
            return new SdlcBundleInputValidation(
                IsValid: false,
                Status: "InvalidPath",
                CleanedInput: cleaned,
                NormalizedStoredPath: null,
                ResolvedRootPath: null,
                DirectoryExists: false,
                HasGuardrailsScript: false,
                HasVerifyGateScript: false,
                Error: "SDLC bundle path must be an absolute path or start with '~/' (relative paths are not allowed).");
        }

        var validation = ValidateBundle(cleaned, homeDirectoryOverride);
        if (!validation.DirectoryExists)
        {
            return new SdlcBundleInputValidation(
                IsValid: false,
                Status: "MissingDirectory",
                CleanedInput: cleaned,
                NormalizedStoredPath: null,
                ResolvedRootPath: validation.ResolvedRootPath,
                DirectoryExists: false,
                HasGuardrailsScript: false,
                HasVerifyGateScript: false,
                Error: $"SDLC bundle directory does not exist: '{cleaned}'.");
        }

        var hasGuardrails = validation.GuardrailsScriptPath is not null;
        var hasVerifyGate = validation.VerifyGateScriptPath is not null;

        if (!hasGuardrails)
        {
            return new SdlcBundleInputValidation(
                IsValid: false,
                Status: "MissingScript",
                CleanedInput: cleaned,
                NormalizedStoredPath: null,
                ResolvedRootPath: validation.ResolvedRootPath,
                DirectoryExists: true,
                HasGuardrailsScript: false,
                HasVerifyGateScript: hasVerifyGate,
                Error: $"SDLC bundle directory '{cleaned}' is missing 'hooks/sdlc-guardrails.mjs' in flat, monorepo (plugins/antigravity-sdlc), or installed (config/plugins/antigravity-sdlc) layout.");
        }

        var warning = hasVerifyGate
            ? null
            : $"WARNING: 'scripts/verify-gate.mjs' was not found under SdlcBundlePath '{cleaned}' — preset 'verify_gate' will be unavailable (regular run_checks remain active).";

        var storedPath = isPortableTilde ? cleaned : validation.ResolvedRootPath!;

        return new SdlcBundleInputValidation(
            IsValid: true,
            Status: "Linked",
            CleanedInput: cleaned,
            NormalizedStoredPath: storedPath,
            ResolvedRootPath: validation.ResolvedRootPath,
            DirectoryExists: true,
            HasGuardrailsScript: true,
            HasVerifyGateScript: hasVerifyGate,
            Warning: warning);
    }

    public static SdlcContextDirectoriesResult InspectContextDirectories(
        string? bundleRoot,
        string? homeDirectoryOverride = null)
    {
        var normalizedRoot = NormalizeBundleRoot(bundleRoot, homeDirectoryOverride);
        if (string.IsNullOrWhiteSpace(normalizedRoot) || !Directory.Exists(normalizedRoot))
        {
            return new SdlcContextDirectoriesResult(false, false, false);
        }

        var canonicalRoot = ResolveCanonicalPath(normalizedRoot);
        if (canonicalRoot is null || !Directory.Exists(canonicalRoot))
        {
            return new SdlcContextDirectoriesResult(false, false, false);
        }

        return new SdlcContextDirectoriesResult(
            HasAgentsDir: HasContainedDirectoryFailClosed(canonicalRoot, AgentCandidateDirs),
            HasRulesDir: HasContainedDirectoryFailClosed(canonicalRoot, RuleCandidateDirs),
            HasSkillsDir: HasContainedDirectoryFailClosed(canonicalRoot, SkillCandidateDirs));
    }

    public static SdlcContextCatalogResult DiscoverContextCatalog(
        string? bundleRoot,
        Func<string, bool> isValidArtifactName,
        Func<string, bool>? isSecretRelativePath = null,
        string? homeDirectoryOverride = null)
    {
        ArgumentNullException.ThrowIfNull(isValidArtifactName);

        var normalizedRoot = NormalizeBundleRoot(bundleRoot, homeDirectoryOverride);
        if (string.IsNullOrWhiteSpace(normalizedRoot) || !Directory.Exists(normalizedRoot))
        {
            return new SdlcContextCatalogResult(false, [], [], [], false);
        }

        var canonicalRoot = ResolveCanonicalPath(normalizedRoot);
        if (canonicalRoot is null || !Directory.Exists(canonicalRoot))
        {
            return new SdlcContextCatalogResult(false, [], [], [], false);
        }

        var agents = DiscoverMarkdownArtifacts(canonicalRoot, AgentCandidateDirs, isValidArtifactName, isSecretRelativePath);
        var rules = DiscoverMarkdownArtifacts(canonicalRoot, RuleCandidateDirs, isValidArtifactName, isSecretRelativePath);
        var skills = DiscoverSkillArtifacts(canonicalRoot, SkillCandidateDirs, isValidArtifactName, isSecretRelativePath);
        var hasVerifyGate = ResolveScriptPath(normalizedRoot, "scripts", "verify-gate.mjs", homeDirectoryOverride) is not null;

        return new SdlcContextCatalogResult(
            BundleExists: true,
            Agents: agents,
            Rules: rules,
            Skills: skills,
            HasVerifyGate: hasVerifyGate);
    }

    private static IReadOnlyList<string> DiscoverMarkdownArtifacts(
        string canonicalRoot,
        IReadOnlyList<string> candidateDirs,
        Func<string, bool> isValidArtifactName,
        Func<string, bool>? isSecretRelativePath)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = new List<string>();

        foreach (var relativeDir in candidateDirs)
        {
            var segments = relativeDir.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0 || segments.Any(IsUnsafeRelativeSegment))
            {
                continue;
            }

            var dirContainment = ResolveContainedEntryUnderRoot(canonicalRoot, segments, expectDirectory: true);
            if (dirContainment.Outcome != ContainedEntryOutcome.Found || string.IsNullOrWhiteSpace(dirContainment.CanonicalPath))
            {
                continue;
            }

            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(dirContainment.CanonicalPath, "*.md", SearchOption.TopDirectoryOnly);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var file in files)
            {
                var fileName = Path.GetFileName(file);
                if (!fileName.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || fileName.Length <= 3)
                {
                    continue;
                }

                var artifactName = fileName[..^3];
                if (!isValidArtifactName(artifactName) || IsUnsafeRelativeSegment(fileName))
                {
                    continue;
                }

                var relCandidate = $"{relativeDir}/{fileName}";
                if (isSecretRelativePath?.Invoke(relCandidate) == true)
                {
                    continue;
                }

                string[] fileSegments = [.. segments, fileName];
                if (!IsContainedNonSecretFile(canonicalRoot, fileSegments, isSecretRelativePath))
                {
                    continue;
                }

                if (seen.Add(artifactName))
                {
                    names.Add(artifactName);
                }
            }
        }

        names.Sort(StringComparer.OrdinalIgnoreCase);
        return names;
    }

    private static IReadOnlyList<string> DiscoverSkillArtifacts(
        string canonicalRoot,
        IReadOnlyList<string> candidateDirs,
        Func<string, bool> isValidArtifactName,
        Func<string, bool>? isSecretRelativePath)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = new List<string>();

        foreach (var relativeDir in candidateDirs)
        {
            var segments = relativeDir.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0 || segments.Any(IsUnsafeRelativeSegment))
            {
                continue;
            }

            var dirContainment = ResolveContainedEntryUnderRoot(canonicalRoot, segments, expectDirectory: true);
            if (dirContainment.Outcome != ContainedEntryOutcome.Found || string.IsNullOrWhiteSpace(dirContainment.CanonicalPath))
            {
                continue;
            }

            IEnumerable<string> subdirs;
            try
            {
                subdirs = Directory.EnumerateDirectories(dirContainment.CanonicalPath, "*", SearchOption.TopDirectoryOnly);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var subdir in subdirs)
            {
                var skillName = Path.GetFileName(subdir);
                if (!isValidArtifactName(skillName) || IsUnsafeRelativeSegment(skillName))
                {
                    continue;
                }

                var relCandidate = $"{relativeDir}/{skillName}/SKILL.md";
                if (isSecretRelativePath?.Invoke(relCandidate) == true)
                {
                    continue;
                }

                string[] skillFileSegments = [.. segments, skillName, "SKILL.md"];
                if (!IsContainedNonSecretFile(canonicalRoot, skillFileSegments, isSecretRelativePath))
                {
                    continue;
                }

                if (seen.Add(skillName))
                {
                    names.Add(skillName);
                }
            }
        }

        names.Sort(StringComparer.OrdinalIgnoreCase);
        return names;
    }

    private static bool IsContainedNonSecretFile(
        string canonicalRoot,
        string[] segments,
        Func<string, bool>? isSecretRelativePath)
    {
        var fileContainment = ResolveContainedEntryUnderRoot(canonicalRoot, segments, expectDirectory: false);
        if (fileContainment.Outcome != ContainedEntryOutcome.Found ||
            string.IsNullOrWhiteSpace(fileContainment.CanonicalPath))
        {
            return false;
        }

        var canonicalRel = Path.GetRelativePath(canonicalRoot, fileContainment.CanonicalPath).Replace('\\', '/');
        if (Path.IsPathRooted(canonicalRel) || canonicalRel.StartsWith("..", StringComparison.Ordinal))
        {
            return false;
        }

        if (canonicalRel != "." && isSecretRelativePath?.Invoke(canonicalRel) == true)
        {
            return false;
        }

        return true;
    }

    private static bool HasContainedDirectoryFailClosed(string canonicalRoot, IReadOnlyList<string> candidateDirs)
    {
        var found = false;
        foreach (var relativeDir in candidateDirs)
        {
            var segments = relativeDir.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0 || segments.Any(IsUnsafeRelativeSegment))
            {
                return false;
            }

            var containment = ResolveContainedEntryUnderRoot(canonicalRoot, segments, expectDirectory: true);
            if (containment.Outcome == ContainedEntryOutcome.SecurityViolation)
            {
                // Fail-closed if any candidate directory is a broken/cyclic/escaping symlink or junction.
                return false;
            }

            if (containment.Outcome == ContainedEntryOutcome.Found)
            {
                found = true;
            }
        }

        return found;
    }

    public static string? DetectDefaultGeminiBundlePath(string? homeDirectoryOverride = null)
    {
        var validation = ValidateBundle("~/.gemini", homeDirectoryOverride);
        return validation.GuardrailsScriptPath is not null ? "~/.gemini" : null;
    }

    private enum ContainedEntryOutcome
    {
        NotFound,
        Found,
        SecurityViolation
    }

    private readonly record struct ContainedEntryResult(
        ContainedEntryOutcome Outcome,
        string? CanonicalPath,
        bool HadInternalLink);

    private readonly record struct SegmentLinkInfo(
        bool Exists,
        bool WasLink,
        bool IsBrokenLink,
        string? ResolvedTarget);

    private static ContainedEntryResult ResolveContainedEntryUnderRoot(
        string canonicalRoot,
        string[] relativeSegments,
        bool expectDirectory)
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
                    return new ContainedEntryResult(ContainedEntryOutcome.SecurityViolation, null, hadInternalLink);
                }

                if (linkInfo.WasLink)
                {
                    hadInternalLink = true;
                    if (!linkInfo.Exists || string.IsNullOrWhiteSpace(linkInfo.ResolvedTarget))
                    {
                        return new ContainedEntryResult(ContainedEntryOutcome.SecurityViolation, null, true);
                    }

                    hops++;
                    if (hops > MaxSymlinkHops)
                    {
                        return new ContainedEntryResult(ContainedEntryOutcome.SecurityViolation, null, true);
                    }

                    var resolvedTarget = ResolveCanonicalPath(linkInfo.ResolvedTarget);
                    if (resolvedTarget is null || !IsPathWithinOrEqual(canonicalRoot, resolvedTarget))
                    {
                        return new ContainedEntryResult(ContainedEntryOutcome.SecurityViolation, null, true);
                    }

                    if (i == remaining.Length - 1)
                    {
                        var targetMatches = expectDirectory
                            ? Directory.Exists(resolvedTarget)
                            : File.Exists(resolvedTarget);
                        return targetMatches
                            ? new ContainedEntryResult(ContainedEntryOutcome.Found, resolvedTarget, true)
                            : new ContainedEntryResult(ContainedEntryOutcome.SecurityViolation, null, true);
                    }

                    currentBase = resolvedTarget;
                    remaining = remaining[(i + 1)..];
                    restarted = true;
                    break;
                }

                if (!linkInfo.Exists)
                {
                    return new ContainedEntryResult(ContainedEntryOutcome.NotFound, null, hadInternalLink);
                }

                walked = step;
            }

            if (!restarted)
            {
                var finalCanonical = CanonicalizeMacOsSystemPrefix(Path.GetFullPath(walked));
                if (!IsPathWithinOrEqual(canonicalRoot, finalCanonical))
                {
                    return new ContainedEntryResult(ContainedEntryOutcome.SecurityViolation, null, hadInternalLink);
                }

                var finalMatches = expectDirectory
                    ? Directory.Exists(finalCanonical)
                    : File.Exists(finalCanonical);
                return finalMatches
                    ? new ContainedEntryResult(ContainedEntryOutcome.Found, finalCanonical, hadInternalLink)
                    : new ContainedEntryResult(ContainedEntryOutcome.NotFound, null, hadInternalLink);
            }
        }

        return new ContainedEntryResult(ContainedEntryOutcome.SecurityViolation, null, hadInternalLink);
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
