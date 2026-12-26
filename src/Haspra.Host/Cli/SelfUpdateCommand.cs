using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Haspra.Core.Common;

namespace Haspra.Host.Cli;

public static partial class SelfUpdateCommand
{
    public const string DefaultRepository = "kevinap29/haspra";
    public const long MaxArchiveBytes = 200L * 1024 * 1024;
    public const long MaxExtractedBundleBytes = 500L * 1024 * 1024;
    public const int MaxBundleEntries = 1000;
    public const long MaxChecksumsBytes = 1L * 1024 * 1024;
    public const long MaxReleaseMetadataBytes = 2L * 1024 * 1024;
    public const string BundleManifestFileName = ".haspra-bundle-manifest.json";
    public const string WindowsDaemonBinaryName = "haspraw.exe";
    private const int MaxRedirects = 5;
    private const string GitHubApiHost = "api.github.com";
    private const string GitHubApiVersion = "2022-11-28";
    private const string PrivateRepo404Hint =
        "Hint: If this is a private repository, set HASPRA_GITHUB_TOKEN (or GITHUB_TOKEN / GH_TOKEN) to a fine-grained PAT with 'Contents: Read-only' permission.";
    private const string AuthenticatedRepo404Hint =
        "Hint: Verify that your GitHub token has access to this repository with 'Contents: Read-only' permission and that the requested release exists.";
    private const string InvalidGitHubTokenHint =
        "Hint: Verify that your GitHub token is valid, not expired, and has 'Contents: Read-only' access to this repository.";

    private static readonly string[] GitHubTokenEnvVars =
    [
        "HASPRA_GITHUB_TOKEN",
        "GITHUB_TOKEN",
        "GH_TOKEN"
    ];

    private static readonly JsonSerializerOptions BundleManifestJsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private static readonly HashSet<string> TrustedHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "github.com",
        GitHubApiHost,
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com"
    };

    [GeneratedRegex(@"^v?[0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z.-]+)?$", RegexOptions.CultureInvariant)]
    private static partial Regex ReleaseTagRegex();

    [GeneratedRegex(@"^\s*([0-9a-fA-F]{64})\s+[\*]?(\./)?([^\s]+)\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex ChecksumLineRegex();

    private sealed class ParsedArgs
    {
        public bool ShowHelp { get; set; }
        public bool CheckOnly { get; set; }
        public string? RequestedVersion { get; set; }
        public bool RestartService { get; set; }
        public bool NoRestart { get; set; }
        public bool SyncClients { get; set; }
    }

    public static void CleanupStaleBackupBinary(string? exePathOverride = null) =>
        CleanupStaleBackupBinary(exePathOverride, IsUnsafeBundleTargetDirectory);

    internal static void CleanupStaleBackupBinary(
        string? exePathOverride,
        Func<string?, bool> isUnsafeBundleTargetDirectory)
    {
        try
        {
            var exePath = string.IsNullOrWhiteSpace(exePathOverride)
                ? Environment.ProcessPath
                : exePathOverride;
            if (string.IsNullOrWhiteSpace(exePath))
            {
                return;
            }

            var backupPath = exePath + ".old";
            if (File.Exists(backupPath))
            {
                try { File.Delete(backupPath); } catch { }
            }

            var directory = Path.GetDirectoryName(exePath);
            var fileName = Path.GetFileName(exePath);
            if (!string.IsNullOrWhiteSpace(directory) &&
                Directory.Exists(directory))
            {
                if (!string.IsNullOrWhiteSpace(fileName))
                {
                    foreach (var staleBackup in Directory.EnumerateFiles(directory, $"{fileName}.*.old"))
                    {
                        try { File.Delete(staleBackup); } catch { }
                    }
                }

                if (!isUnsafeBundleTargetDirectory(directory))
                {
                    foreach (var dirPattern in new[] { ".old-*", ".staging-*" })
                    {
                        foreach (var staleDir in Directory.EnumerateDirectories(directory, dirPattern))
                        {
                            DeleteDirectoryNoFollow(staleDir);
                        }
                    }
                }
            }
        }
        catch
        {
            // Best-effort cleanup on startup; never interrupt CLI or daemon execution.
        }
    }

    public static bool IsTrustedGitHubUrl(string? rawUrl, out Uri? uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            return false;
        }

        if (!Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out var parsed))
        {
            return false;
        }

        if (!string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(parsed.UserInfo) || !parsed.IsDefaultPort)
        {
            return false;
        }

        if (!TrustedHosts.Contains(parsed.Host))
        {
            return false;
        }

        uri = parsed;
        return true;
    }

    public static string GetCurrentRid()
    {
        if (OperatingSystem.IsWindows())
        {
            return "win-x64";
        }

        if (OperatingSystem.IsMacOS())
        {
            return RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "osx-arm64" : "osx-x64";
        }

        return "linux-x64";
    }

    public static bool TryGetAssetInfo(
        string rid,
        out string assetName,
        out string binaryName,
        out bool isZip) =>
        TryGetAssetInfo(rid, out assetName, out binaryName, out isZip, out _);

    public static bool TryGetAssetInfo(
        string rid,
        out string assetName,
        out string binaryName,
        out bool isZip,
        out bool isDirectoryBundle)
    {
        switch (rid.Trim().ToLowerInvariant())
        {
            case "win-x64":
                assetName = "haspra-win-x64-bundle.zip";
                binaryName = "haspra.exe";
                isZip = true;
                isDirectoryBundle = true;
                return true;
            case "linux-x64":
                assetName = "haspra-linux-x64.tar.gz";
                binaryName = "haspra";
                isZip = false;
                isDirectoryBundle = false;
                return true;
            case "osx-arm64":
                assetName = "haspra-osx-arm64.tar.gz";
                binaryName = "haspra";
                isZip = false;
                isDirectoryBundle = false;
                return true;
            case "osx-x64":
                assetName = "haspra-osx-x64.tar.gz";
                binaryName = "haspra";
                isZip = false;
                isDirectoryBundle = false;
                return true;
            default:
                assetName = string.Empty;
                binaryName = string.Empty;
                isZip = false;
                isDirectoryBundle = false;
                return false;
        }
    }

    public static bool TryParseChecksumForAsset(string checksumsText, string assetName, out byte[] expectedHash)
    {
        expectedHash = [];
        if (string.IsNullOrWhiteSpace(checksumsText) || string.IsNullOrWhiteSpace(assetName))
        {
            return false;
        }

        using var reader = new StringReader(checksumsText);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var match = ChecksumLineRegex().Match(line);
            if (!match.Success)
            {
                continue;
            }

            var fileName = match.Groups[3].Value;
            if (!string.Equals(fileName, assetName, StringComparison.Ordinal))
            {
                continue;
            }

            try
            {
                var bytes = Convert.FromHexString(match.Groups[1].Value);
                if (bytes.Length == 32)
                {
                    expectedHash = bytes;
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        return false;
    }

    public static bool IsUnsafeArchiveEntryName(string? entryName)
    {
        if (string.IsNullOrWhiteSpace(entryName))
        {
            return true;
        }

        if (entryName.Contains('\0') || entryName.Any(char.IsControl))
        {
            return true;
        }

        if (entryName.StartsWith('/') || entryName.StartsWith('\\') || Path.IsPathRooted(entryName))
        {
            return true;
        }

        if (entryName.Contains(':'))
        {
            return true;
        }

        var segments = entryName.Split(['/', '\\'], StringSplitOptions.None);
        foreach (var seg in segments)
        {
            if (seg == "..")
            {
                return true;
            }
        }

        return false;
    }

    public static string? ResolveGitHubToken(string? overrideToken = null)
    {
        if (overrideToken is not null)
        {
            return string.IsNullOrWhiteSpace(overrideToken) ? null : overrideToken.Trim();
        }

        foreach (var envVar in GitHubTokenEnvVars)
        {
            var value = Environment.GetEnvironmentVariable(envVar);
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value.Trim();
            }
        }

        return null;
    }

    private static bool IsValidGitHubToken(string token)
    {
        foreach (var ch in token)
        {
            if (char.IsControl(ch) || char.IsWhiteSpace(ch) || ch > 0x7E)
            {
                return false;
            }
        }

        return true;
    }

    public static async Task<int> ExecuteAsync(
        string[] args,
        TextWriter? stdout = null,
        TextWriter? stderr = null,
        CancellationToken ct = default,
        HttpMessageHandler? httpHandler = null,
        string? currentVersionOverride = null,
        string? targetExecutablePathOverride = null,
        string? targetRidOverride = null,
        string? githubTokenOverride = null,
        Func<TextWriter, TextWriter, bool, CancellationToken, Task<bool>>? restartServiceOverride = null,
        Func<TextWriter, TextWriter, bool, string?, CancellationToken, Task<ServiceRestartStatus>>? restartServiceStatusOverride = null)
    {
        var outWriter = stdout ?? Console.Out;
        var errWriter = stderr ?? Console.Error;

        if (!TryParseArgs(args, out var parsed, out var parseError))
        {
            errWriter.WriteLine(parseError);
            WriteUsage(errWriter);
            return 1;
        }

        if (parsed.ShowHelp)
        {
            WriteUsage(outWriter);
            return 0;
        }

        var currentVersionText = HaspraVersion.NormalizeVersion(currentVersionOverride ?? HaspraVersion.Current);
        if (!HaspraVersion.TryParseSemVer(currentVersionText, out var currentSemVer))
        {
            errWriter.WriteLine($"Current Haspra version '{currentVersionText}' is not a valid SemVer.");
            return 1;
        }

        string? normalizedRequestedTag = null;
        if (!string.IsNullOrWhiteSpace(parsed.RequestedVersion))
        {
            var rawTag = parsed.RequestedVersion.Trim();
            if (!ReleaseTagRegex().IsMatch(rawTag) || !HaspraVersion.TryParseSemVer(rawTag, out _))
            {
                errWriter.WriteLine($"Invalid --version value '{rawTag}'. Expected SemVer like v0.4.0.");
                return 1;
            }

            normalizedRequestedTag = rawTag.StartsWith('v') || rawTag.StartsWith('V')
                ? "v" + rawTag[1..]
                : "v" + rawTag;
        }

        var rid = string.IsNullOrWhiteSpace(targetRidOverride) ? GetCurrentRid() : targetRidOverride.Trim();
        if (!TryGetAssetInfo(rid, out var assetName, out var binaryName, out var isZip, out var isDirectoryBundle))
        {
            errWriter.WriteLine($"Unsupported platform RID '{rid}'. Supported: win-x64, linux-x64, osx-arm64, osx-x64.");
            return 1;
        }

        var githubToken = ResolveGitHubToken(githubTokenOverride);
        if (githubToken is not null && !IsValidGitHubToken(githubToken))
        {
            errWriter.WriteLine(
                "Invalid GitHub token: token must not contain control characters, whitespace, or non-ASCII characters.");
            return 1;
        }

        var apiUrl = normalizedRequestedTag is null
            ? $"https://{GitHubApiHost}/repos/{DefaultRepository}/releases/latest"
            : $"https://{GitHubApiHost}/repos/{DefaultRepository}/releases/tags/{normalizedRequestedTag}";

        using var ownsHandler = httpHandler is null
            ? new SocketsHttpHandler { AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(15) }
            : null;

        using var httpClient = new HttpClient(httpHandler ?? ownsHandler!, disposeHandler: false)
        {
            Timeout = TimeSpan.FromMinutes(3)
        };
        httpClient.DefaultRequestHeaders.UserAgent.Clear();
        httpClient.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("haspra", currentSemVer.ToString()));

        // Step 1: Fetch GitHub Release JSON
        byte[] releaseBytes;
        try
        {
            if (!IsTrustedGitHubUrl(apiUrl, out var apiUri) || apiUri is null)
            {
                errWriter.WriteLine($"Untrusted release API URL: '{apiUrl}'.");
                return 1;
            }

            releaseBytes = await DownloadBytesTrustedAsync(
                httpClient,
                apiUri,
                MaxReleaseMetadataBytes,
                ct,
                acceptMediaType: "application/vnd.github+json",
                githubToken: githubToken).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            errWriter.WriteLine($"Failed to fetch release metadata from GitHub: {SanitizeErrorMessage(ex.Message, githubToken)}");
            WriteGitHubAuthHintIfApplicable(
                errWriter,
                ex.StatusCode,
                hasToken: githubToken is not null,
                includePrivateRepo404Hint: true);
            return 1;
        }
        catch (Exception ex)
        {
            errWriter.WriteLine($"Failed to fetch release metadata from GitHub: {SanitizeErrorMessage(ex.Message, githubToken)}");
            return 1;
        }

        string tagName;
        string? htmlUrl;
        string? assetApiUrl = null;
        string? assetBrowserUrl = null;
        string? checksumsApiUrl = null;
        string? checksumsBrowserUrl = null;

        try
        {
            using var doc = JsonDocument.Parse(releaseBytes);
            var root = doc.RootElement;

            tagName = root.TryGetProperty("tag_name", out var tagProp) ? tagProp.GetString() ?? string.Empty : string.Empty;
            htmlUrl = root.TryGetProperty("html_url", out var htmlProp) ? htmlProp.GetString() : null;

            if (root.TryGetProperty("assets", out var assetsProp) && assetsProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assetsProp.EnumerateArray())
                {
                    var name = asset.TryGetProperty("name", out var nProp) && nProp.ValueKind == JsonValueKind.String
                        ? nProp.GetString()
                        : null;
                    var apiAssetUrl = asset.TryGetProperty("url", out var apiUrlProp) && apiUrlProp.ValueKind == JsonValueKind.String
                        ? apiUrlProp.GetString()
                        : null;
                    var browserUrl = asset.TryGetProperty("browser_download_url", out var browserUrlProp) && browserUrlProp.ValueKind == JsonValueKind.String
                        ? browserUrlProp.GetString()
                        : null;

                    if (string.Equals(name, assetName, StringComparison.Ordinal))
                    {
                        assetApiUrl = apiAssetUrl;
                        assetBrowserUrl = browserUrl;
                    }
                    else if (string.Equals(name, "SHA256SUMS.txt", StringComparison.Ordinal))
                    {
                        checksumsApiUrl = apiAssetUrl;
                        checksumsBrowserUrl = browserUrl;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            errWriter.WriteLine($"Failed to parse GitHub release JSON: {SanitizeErrorMessage(ex.Message, githubToken)}");
            return 1;
        }

        // Step 2: Validate tag_name & SemVer comparison
        if (!HaspraVersion.TryParseSemVer(tagName, out var latestSemVer))
        {
            errWriter.WriteLine($"Release metadata returned invalid tag_name '{tagName}'.");
            return 1;
        }

        var cmp = latestSemVer.CompareTo(currentSemVer);
        if (parsed.CheckOnly)
        {
            outWriter.WriteLine($"Current version : v{currentSemVer}");
            outWriter.WriteLine($"Latest version  : v{latestSemVer}");
            if (!string.IsNullOrWhiteSpace(htmlUrl))
            {
                outWriter.WriteLine($"Release URL     : {htmlUrl}");
            }

            outWriter.WriteLine(cmp > 0
                ? $"Update available: v{currentSemVer} -> v{latestSemVer}. Run 'haspra update' to install."
                : $"Haspra is up to date (v{currentSemVer}).");
            return 0;
        }

        if (normalizedRequestedTag is null && cmp <= 0)
        {
            outWriter.WriteLine($"Haspra is already up to date (v{currentSemVer}).");
            if (parsed.RestartService)
            {
                var restartStatus = await TryRestartDaemonAfterUpdateAsync(
                    outWriter,
                    errWriter,
                    quietWhenMissing: false,
                    expectedVersion: currentSemVer.ToString(),
                    targetExecutablePathOverride,
                    restartServiceOverride,
                    restartServiceStatusOverride,
                    ct).ConfigureAwait(false);
                return restartStatus == ServiceRestartStatus.Restarted ? 0 : 1;
            }

            return 0;
        }

        // Step 3: Select asset URLs (API URL for private/authenticated repos, browser URL for public) and validate Host Allowlist (Fail-Closed)
        var hasGitHubToken = githubToken is not null;
        var assetDownloadUrl = hasGitHubToken
            ? (!string.IsNullOrWhiteSpace(assetApiUrl) ? assetApiUrl : assetBrowserUrl)
            : assetBrowserUrl;
        var checksumsDownloadUrl = hasGitHubToken
            ? (!string.IsNullOrWhiteSpace(checksumsApiUrl) ? checksumsApiUrl : checksumsBrowserUrl)
            : checksumsBrowserUrl;
        var assetAcceptMediaType = hasGitHubToken ? "application/octet-stream" : null;

        if (string.IsNullOrWhiteSpace(assetDownloadUrl))
        {
            errWriter.WriteLine($"Release '{tagName}' does not contain required asset '{assetName}'.");
            return 1;
        }

        if (string.IsNullOrWhiteSpace(checksumsDownloadUrl))
        {
            errWriter.WriteLine($"Release '{tagName}' is missing mandatory 'SHA256SUMS.txt'. Aborting update (fail-closed).");
            return 1;
        }

        if (!IsTrustedGitHubUrl(assetDownloadUrl, out var assetUri) || assetUri is null)
        {
            errWriter.WriteLine($"Rejected untrusted asset download URL: '{assetDownloadUrl}'.");
            return 1;
        }

        if (!IsTrustedGitHubUrl(checksumsDownloadUrl, out var checksumsUri) || checksumsUri is null)
        {
            errWriter.WriteLine($"Rejected untrusted SHA256SUMS.txt download URL: '{checksumsDownloadUrl}'.");
            return 1;
        }

        // Resolve target executable path BEFORE downloading/writing
        var targetExePath = ResolveTargetExecutablePath(targetExecutablePathOverride, out var targetError);
        if (targetExePath is null)
        {
            errWriter.WriteLine(targetError);
            return 1;
        }

        var tempDir = Path.Combine(Path.GetTempPath(), $"haspra-update-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var archivePath = Path.Combine(tempDir, assetName);
            var stagedBinaryPath = Path.Combine(tempDir, binaryName);

            // Step 4: Download SHA256SUMS.txt + Archive with strict size caps & redirect host allowlist
            outWriter.WriteLine($"Downloading {assetName} (v{latestSemVer})...");
            var checksumsBytes = await DownloadBytesTrustedAsync(
                httpClient,
                checksumsUri,
                MaxChecksumsBytes,
                ct,
                acceptMediaType: assetAcceptMediaType,
                githubToken: githubToken).ConfigureAwait(false);
            var checksumsText = Encoding.UTF8.GetString(checksumsBytes);

            if (!TryParseChecksumForAsset(checksumsText, assetName, out var expectedHash))
            {
                errWriter.WriteLine($"SHA-256 checksum entry for '{assetName}' was not found in SHA256SUMS.txt. Aborting update.");
                return 1;
            }

            await DownloadToFileTrustedAsync(
                httpClient,
                assetUri,
                archivePath,
                MaxArchiveBytes,
                ct,
                acceptMediaType: assetAcceptMediaType,
                githubToken: githubToken).ConfigureAwait(false);

            // Step 5: Constant-time SHA-256 verification (Fail-Closed)
            byte[] actualHash;
            await using (var archiveStream = File.OpenRead(archivePath))
            {
                actualHash = await SHA256.HashDataAsync(archiveStream, ct).ConfigureAwait(false);
            }

            if (!CryptographicOperations.FixedTimeEquals(actualHash, expectedHash))
            {
                errWriter.WriteLine(
                    $"SHA-256 verification FAILED for '{assetName}'! Expected '{Convert.ToHexStringLower(expectedHash)}', got '{Convert.ToHexStringLower(actualHash)}'.");
                return 1;
            }

            outWriter.WriteLine($"SHA-256 verified: {Convert.ToHexStringLower(actualHash)}");

            // Step 6 & 7: Safe Extraction + Atomic Swap
            if (isDirectoryBundle)
            {
                var stagedBundleDir = Path.Combine(tempDir, "bundle");
                var extractionResult = await ExtractBundleFromZipAsync(archivePath, stagedBundleDir, ct).ConfigureAwait(false);
                if (!extractionResult.Success)
                {
                    errWriter.WriteLine(extractionResult.Error);
                    return 1;
                }

                var targetInstallDir = Path.GetDirectoryName(targetExePath);
                var swapResult = await AtomicSwapDirectoryBundleAsync(
                    stagedBundleDir,
                    targetInstallDir ?? string.Empty,
                    ct).ConfigureAwait(false);

                if (!swapResult.Success)
                {
                    errWriter.WriteLine(swapResult.Error);
                    return 1;
                }
            }
            else
            {
                var extractionResult = isZip
                    ? await ExtractExactBinaryFromZipAsync(archivePath, binaryName, stagedBinaryPath, ct).ConfigureAwait(false)
                    : await ExtractExactBinaryFromTarGzAsync(archivePath, binaryName, stagedBinaryPath, ct).ConfigureAwait(false);

                if (!extractionResult.Success)
                {
                    errWriter.WriteLine(extractionResult.Error);
                    return 1;
                }

                // On Linux/macOS single-file bundles, replacing the running executable on disk invalidates
                // lazy bundle-entry offsets for assemblies not yet loaded into memory (notably
                // System.Diagnostics.Process used during --restart and ClientsSyncCommand during --sync-clients).
                // Preload all post-swap assemblies eagerly BEFORE AtomicSwapBinaryAsync.
                if (!OperatingSystem.IsWindows())
                {
                    PreloadPostSwapDependenciesForUnixSingleFile();
                }

                var swapResult = await AtomicSwapBinaryAsync(
                    stagedBinaryPath,
                    targetExePath,
                    allowMacOsCodesign: targetExecutablePathOverride is null,
                    ct).ConfigureAwait(false);

                if (!swapResult.Success)
                {
                    errWriter.WriteLine(swapResult.Error);
                    return 1;
                }
            }

            outWriter.WriteLine($"Updated Haspra to v{latestSemVer} at: {targetExePath}");

            if (!parsed.NoRestart)
            {
                var restartStatus = await TryRestartDaemonAfterUpdateAsync(
                    outWriter,
                    errWriter,
                    quietWhenMissing: !parsed.RestartService,
                    expectedVersion: latestSemVer.ToString(),
                    targetExecutablePathOverride,
                    restartServiceOverride,
                    restartServiceStatusOverride,
                    ct,
                    updatedBinaryPathForDelegation: !isDirectoryBundle && !OperatingSystem.IsWindows() ? targetExePath : null).ConfigureAwait(false);

                if (restartStatus == ServiceRestartStatus.Failed ||
                    (parsed.RestartService && restartStatus != ServiceRestartStatus.Restarted))
                {
                    return 1;
                }
            }

            if (parsed.SyncClients)
            {
                var syncExit = await ClientsSyncCommand
                    .ExecuteAsync(["clients", "sync", "--targets", "detected"], outWriter, errWriter, ct)
                    .ConfigureAwait(false);
                if (syncExit != 0)
                {
                    return syncExit;
                }
            }
            else
            {
                outWriter.WriteLine("Tip: run 'haspra clients sync --targets detected --dry-run' to refresh opt-in IDE client packs (or pass --sync-clients).");
            }

            return 0;
        }
        catch (HttpRequestException ex)
        {
            errWriter.WriteLine($"Update failed: {SanitizeErrorMessage(ex.Message, githubToken)}");
            WriteGitHubAuthHintIfApplicable(
                errWriter,
                ex.StatusCode,
                hasToken: githubToken is not null,
                includePrivateRepo404Hint: false);
            return 1;
        }
        catch (Exception ex)
        {
            errWriter.WriteLine($"Update failed: {SanitizeErrorMessage(ex.Message, githubToken)}");
            return 1;
        }
        finally
        {
            DeleteDirectoryNoFollow(tempDir);
        }
    }

    internal static void PreloadPostSwapDependenciesForUnixSingleFile()
    {
        // Eagerly touch managed types/assemblies required after overwriting a single-file binary on disk
        // so CoreCLR never needs to read back from the replaced single-file bundle offset.
        _ = typeof(Process).Assembly;
        _ = typeof(ProcessStartInfo).Assembly;
        _ = typeof(HttpClient).Assembly;
        _ = typeof(ServiceManagerCommand).Assembly;
        _ = typeof(ClientsSyncCommand).Assembly;

        RuntimeHelpers.RunClassConstructor(typeof(Process).TypeHandle);
        RuntimeHelpers.RunClassConstructor(typeof(ProcessStartInfo).TypeHandle);
        RuntimeHelpers.RunClassConstructor(typeof(ServiceManagerCommand).TypeHandle);
        RuntimeHelpers.RunClassConstructor(typeof(ClientsSyncCommand).TypeHandle);
    }

    internal static async Task<ServiceRestartStatus> TryDelegateUnixRestartToUpdatedBinaryAsync(
        string updatedBinaryPath,
        TextWriter outWriter,
        TextWriter errWriter,
        bool quietWhenMissing,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(updatedBinaryPath) || !File.Exists(updatedBinaryPath))
        {
            return ServiceRestartStatus.Failed;
        }

        using var proc = new Process();
        proc.StartInfo = new ProcessStartInfo
        {
            FileName = updatedBinaryPath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        proc.StartInfo.ArgumentList.Add("service");
        proc.StartInfo.ArgumentList.Add("restart");

        if (!proc.Start())
        {
            return ServiceRestartStatus.Failed;
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(30));

        var stdoutTask = proc.StandardOutput.ReadToEndAsync(timeoutCts.Token);
        var stderrTask = proc.StandardError.ReadToEndAsync(timeoutCts.Token);

        await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);

        if (proc.ExitCode == 0)
        {
            if (!string.IsNullOrWhiteSpace(stdout))
            {
                outWriter.Write(stdout);
                if (!stdout.EndsWith('\n')) outWriter.WriteLine();
            }

            if (stdout.Contains("No installed", StringComparison.OrdinalIgnoreCase))
            {
                return ServiceRestartStatus.NotInstalled;
            }

            return ServiceRestartStatus.Restarted;
        }

        var combined = $"{stdout}\n{stderr}";
        if (combined.Contains("No installed", StringComparison.OrdinalIgnoreCase))
        {
            if (!quietWhenMissing && !string.IsNullOrWhiteSpace(stdout))
            {
                outWriter.Write(stdout);
                if (!stdout.EndsWith('\n')) outWriter.WriteLine();
            }

            return ServiceRestartStatus.NotInstalled;
        }

        if (!string.IsNullOrWhiteSpace(stderr))
        {
            errWriter.Write(stderr);
            if (!stderr.EndsWith('\n')) errWriter.WriteLine();
        }

        return ServiceRestartStatus.Failed;
    }

    private static async Task<ServiceRestartStatus> TryRestartDaemonAfterUpdateAsync(
        TextWriter outWriter,
        TextWriter errWriter,
        bool quietWhenMissing,
        string expectedVersion,
        string? targetExecutablePathOverride,
        Func<TextWriter, TextWriter, bool, CancellationToken, Task<bool>>? restartServiceOverride,
        Func<TextWriter, TextWriter, bool, string?, CancellationToken, Task<ServiceRestartStatus>>? restartServiceStatusOverride,
        CancellationToken ct,
        string? updatedBinaryPathForDelegation = null)
    {
        if (restartServiceStatusOverride is not null)
        {
            return await restartServiceStatusOverride(outWriter, errWriter, quietWhenMissing, expectedVersion, ct)
                .ConfigureAwait(false);
        }

        if (restartServiceOverride is not null)
        {
            var restarted = await restartServiceOverride(outWriter, errWriter, quietWhenMissing, ct)
                .ConfigureAwait(false);
            return restarted ? ServiceRestartStatus.Restarted : ServiceRestartStatus.NotInstalled;
        }

        if (targetExecutablePathOverride is null)
        {
            // Prefer delegating the post-swap restart to the freshly written Unix binary so all
            // service-restart assemblies execute cleanly from the new single-file bundle.
            if (!OperatingSystem.IsWindows() &&
                !string.IsNullOrWhiteSpace(updatedBinaryPathForDelegation) &&
                File.Exists(updatedBinaryPathForDelegation))
            {
                try
                {
                    var delegated = await TryDelegateUnixRestartToUpdatedBinaryAsync(
                        updatedBinaryPathForDelegation,
                        outWriter,
                        errWriter,
                        quietWhenMissing,
                        ct).ConfigureAwait(false);
                    if (delegated != ServiceRestartStatus.Failed)
                    {
                        return delegated;
                    }
                }
                catch
                {
                    // Fall back to in-process restart using preloaded assemblies
                }
            }

            return await ServiceManagerCommand.RestartInstalledServiceAsync(
                outWriter,
                errWriter,
                ct,
                quietWhenMissing: quietWhenMissing,
                expectedVersion: expectedVersion).ConfigureAwait(false);
        }

        // Never touch a live OS service when targetExecutablePathOverride is set (unit tests) unless explicitly overridden.
        return ServiceRestartStatus.NotInstalled;
    }

    private static void WriteGitHubAuthHintIfApplicable(
        TextWriter errWriter,
        HttpStatusCode? statusCode,
        bool hasToken,
        bool includePrivateRepo404Hint)
    {
        if (statusCode == HttpStatusCode.NotFound)
        {
            if (hasToken)
            {
                errWriter.WriteLine(AuthenticatedRepo404Hint);
            }
            else if (includePrivateRepo404Hint)
            {
                errWriter.WriteLine(PrivateRepo404Hint);
            }

            return;
        }

        if (hasToken && statusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            errWriter.WriteLine(InvalidGitHubTokenHint);
        }
    }

    private static string SanitizeErrorMessage(string? message, string? secret)
    {
        if (string.IsNullOrEmpty(message))
        {
            return string.Empty;
        }

        if (string.IsNullOrEmpty(secret))
        {
            return message;
        }

        return message.Replace(secret, "[REDACTED]", StringComparison.Ordinal);
    }

    private static async Task<byte[]> DownloadBytesTrustedAsync(
        HttpClient client,
        Uri initialUri,
        long maxBytes,
        CancellationToken ct,
        string? acceptMediaType = null,
        string? githubToken = null)
    {
        using var response = await SendTrustedGetAsync(
            client,
            initialUri,
            ct,
            acceptMediaType,
            githubToken).ConfigureAwait(false);
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var ms = new MemoryStream();
        await CopyWithLimitAsync(stream, ms, maxBytes, ct).ConfigureAwait(false);
        return ms.ToArray();
    }

    private static async Task DownloadToFileTrustedAsync(
        HttpClient client,
        Uri initialUri,
        string destinationPath,
        long maxBytes,
        CancellationToken ct,
        string? acceptMediaType = null,
        string? githubToken = null)
    {
        using var response = await SendTrustedGetAsync(
            client,
            initialUri,
            ct,
            acceptMediaType,
            githubToken).ConfigureAwait(false);
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var fs = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        await CopyWithLimitAsync(stream, fs, maxBytes, ct).ConfigureAwait(false);
    }

    private static async Task<HttpResponseMessage> SendTrustedGetAsync(
        HttpClient client,
        Uri initialUri,
        CancellationToken ct,
        string? acceptMediaType = null,
        string? githubToken = null)
    {
        var currentUri = initialUri;
        for (var hop = 0; hop <= MaxRedirects; hop++)
        {
            if (!IsTrustedGitHubUrl(currentUri.AbsoluteUri, out var validatedUri) || validatedUri is null)
            {
                throw new InvalidOperationException($"Rejected untrusted URL '{currentUri}'.");
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, validatedUri);
            var isGitHubApiHost = string.Equals(validatedUri.Host, GitHubApiHost, StringComparison.OrdinalIgnoreCase);
            if (isGitHubApiHost)
            {
                request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", GitHubApiVersion);
                if (!string.IsNullOrWhiteSpace(githubToken))
                {
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", githubToken);
                }

                if (!string.IsNullOrWhiteSpace(acceptMediaType))
                {
                    request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(acceptMediaType));
                }
            }

            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);

            if (IsRedirectStatusCode(response.StatusCode) && response.Headers.Location is not null)
            {
                var location = response.Headers.Location;
                var nextUri = location.IsAbsoluteUri ? location : new Uri(validatedUri, location);
                response.Dispose();

                if (!IsTrustedGitHubUrl(nextUri.AbsoluteUri, out _))
                {
                    throw new InvalidOperationException($"Rejected redirect to untrusted host '{nextUri}'.");
                }

                currentUri = nextUri;
                continue;
            }

            if (!response.IsSuccessStatusCode)
            {
                var statusCode = response.StatusCode;
                var status = (int)statusCode;
                var reason = response.ReasonPhrase;
                response.Dispose();
                throw new HttpRequestException(
                    $"HTTP {status} {reason} while requesting '{validatedUri}'.",
                    inner: null,
                    statusCode: statusCode);
            }

            return response;
        }

        throw new InvalidOperationException($"Exceeded maximum redirect limit ({MaxRedirects}).");
    }

    private static bool IsRedirectStatusCode(HttpStatusCode statusCode) =>
        statusCode is HttpStatusCode.MovedPermanently
            or HttpStatusCode.Found
            or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect
            or HttpStatusCode.PermanentRedirect;

    private static async Task CopyWithLimitAsync(Stream source, Stream destination, long maxBytes, CancellationToken ct) =>
        _ = await CopyWithLimitAndCountAsync(source, destination, maxBytes, ct).ConfigureAwait(false);

    private static async Task<long> CopyWithLimitAndCountAsync(Stream source, Stream destination, long maxBytes, CancellationToken ct)
    {
        var buffer = new byte[81920];
        long totalRead = 0;

        while (true)
        {
            var read = await source.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            totalRead += read;
            if (totalRead > maxBytes)
            {
                throw new InvalidOperationException($"Downloaded payload exceeded maximum allowed size of {maxBytes} bytes.");
            }

            await destination.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
        }

        return totalRead;
    }

    internal sealed record OperationOutcome(bool Success, string? Error = null);

    private sealed record BundleManifest(int SchemaVersion, IReadOnlyList<string> Files);

    public static bool IsUnsafeBundleTargetDirectory(string? targetInstallDir)
    {
        if (string.IsNullOrWhiteSpace(targetInstallDir))
        {
            return true;
        }

        var raw = targetInstallDir.Trim();
        var slashNormalized = raw.Replace('/', '\\').TrimEnd('\\');
        if (string.IsNullOrEmpty(slashNormalized))
        {
            return true;
        }

        // Reject Windows drive roots (e.g. C:\ or C:) and Windows system directories even when checked cross-platform
        if (slashNormalized.Length == 2 && char.IsAsciiLetter(slashNormalized[0]) && slashNormalized[1] == ':')
        {
            return true;
        }

        if (slashNormalized.Length >= 3 && char.IsAsciiLetter(slashNormalized[0]) && slashNormalized[1] == ':' && slashNormalized[2] == '\\')
        {
            var afterDrive = slashNormalized[3..];
            if (string.Equals(afterDrive, "Windows", StringComparison.OrdinalIgnoreCase) ||
                afterDrive.StartsWith("Windows\\", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(afterDrive, "Program Files", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(afterDrive, "Program Files (x86)", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(afterDrive, "ProgramData", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(afterDrive, "Users", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        string fullDir;
        try
        {
            fullDir = Path.GetFullPath(raw);
        }
        catch
        {
            return true;
        }

        var trimmedFull = fullDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var root = Path.GetPathRoot(fullDir)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.IsNullOrEmpty(trimmedFull) ||
            (!string.IsNullOrEmpty(root) && string.Equals(trimmedFull, root, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        static string? NormalizeSpecialFolder(Environment.SpecialFolder folder)
        {
            try
            {
                var p = Environment.GetFolderPath(folder);
                return string.IsNullOrWhiteSpace(p)
                    ? null
                    : Path.GetFullPath(p).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            catch
            {
                return null;
            }
        }

        // Reject Windows directory and any subdirectory inside it (e.g., C:\Windows, C:\Windows\System32)
        var windowsDir = NormalizeSpecialFolder(Environment.SpecialFolder.Windows);
        if (!string.IsNullOrEmpty(windowsDir) &&
            (string.Equals(trimmedFull, windowsDir, cmp) ||
             trimmedFull.StartsWith(windowsDir + Path.DirectorySeparatorChar, cmp)))
        {
            return true;
        }

        Environment.SpecialFolder[] protectedExactFolders =
        [
            Environment.SpecialFolder.System,
            Environment.SpecialFolder.SystemX86,
            Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86,
            Environment.SpecialFolder.CommonApplicationData,
            Environment.SpecialFolder.UserProfile,
            Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolder.ApplicationData,
            Environment.SpecialFolder.Desktop,
            Environment.SpecialFolder.DesktopDirectory,
            Environment.SpecialFolder.MyDocuments
        ];

        foreach (var folder in protectedExactFolders)
        {
            var protectedPath = NormalizeSpecialFolder(folder);
            if (!string.IsNullOrEmpty(protectedPath) && string.Equals(trimmedFull, protectedPath, cmp))
            {
                return true;
            }
        }

        if (!OperatingSystem.IsWindows())
        {
            string[] protectedUnixExact =
            [
                "/bin", "/sbin", "/usr", "/usr/bin", "/usr/local", "/usr/local/bin",
                "/etc", "/var", "/home", "/root", "/tmp", "/opt"
            ];
            foreach (var p in protectedUnixExact)
            {
                if (string.Equals(trimmedFull, p, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    internal static async Task<OperationOutcome> ExtractBundleFromZipAsync(
        string zipPath,
        string stagedBundleDir,
        CancellationToken ct)
    {
        await using var fs = File.OpenRead(zipPath);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false);

        if (archive.Entries.Count == 0)
        {
            return new OperationOutcome(false, "Bundle archive is empty.");
        }

        if (archive.Entries.Count > MaxBundleEntries)
        {
            return new OperationOutcome(
                false,
                $"Archive rejected: entry count ({archive.Entries.Count}) exceeds maximum allowed ({MaxBundleEntries}).");
        }

        var seenNormalizedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var fileEntries = new List<(ZipArchiveEntry Entry, string NormalizedPath)>(archive.Entries.Count);
        var hasCliExe = false;
        var hasDaemonExe = false;
        long declaredTotalBytes = 0;

        // First pass: validate EVERY entry before writing anything (Zip-Slip, symlink, size/count caps, duplicate paths)
        foreach (var entry in archive.Entries)
        {
            if (IsUnsafeArchiveEntryName(entry.FullName))
            {
                return new OperationOutcome(false, $"Archive rejected by Zip-Slip guard: unsafe entry '{entry.FullName}'.");
            }

            // Reject Unix symlinks inside ZIP archives
            var unixMode = (entry.ExternalAttributes >> 16) & 0xF000;
            if (unixMode == 0xA000)
            {
                return new OperationOutcome(false, $"Archive rejected: symbolic link entry '{entry.FullName}' is not permitted.");
            }

            var isDirEntry = entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\');
            var normalized = NormalizeArchiveEntryName(entry.FullName).TrimEnd('/');
            if (string.IsNullOrWhiteSpace(normalized))
            {
                if (isDirEntry)
                {
                    continue;
                }

                return new OperationOutcome(false, $"Archive rejected by Zip-Slip guard: invalid empty entry '{entry.FullName}'.");
            }

            if (HasUnsafeNormalizedSegments(normalized) || IsReservedBundlePath(normalized))
            {
                return new OperationOutcome(false, $"Archive rejected: unsafe or reserved bundle entry '{entry.FullName}'.");
            }

            if (isDirEntry)
            {
                if (string.Equals(normalized, "haspra.exe", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(normalized, WindowsDaemonBinaryName, StringComparison.OrdinalIgnoreCase))
                {
                    return new OperationOutcome(false, $"Archive entry '{entry.FullName}' is a directory, expected executable file.");
                }

                continue;
            }

            if (!seenNormalizedPaths.Add(normalized))
            {
                return new OperationOutcome(false, $"Archive contains duplicate bundle entry '{normalized}'.");
            }

            if (entry.Length < 0 || declaredTotalBytes > MaxExtractedBundleBytes - entry.Length)
            {
                return new OperationOutcome(
                    false,
                    $"Archive rejected: uncompressed bundle size exceeds maximum allowed ({MaxExtractedBundleBytes} bytes).");
            }

            declaredTotalBytes += entry.Length;

            if (string.Equals(normalized, "haspra.exe", StringComparison.OrdinalIgnoreCase))
            {
                hasCliExe = true;
            }
            else if (string.Equals(normalized, WindowsDaemonBinaryName, StringComparison.OrdinalIgnoreCase))
            {
                hasDaemonExe = true;
            }

            fileEntries.Add((entry, normalized));
        }

        if (!hasCliExe)
        {
            return new OperationOutcome(false, "Bundle archive is missing required executable 'haspra.exe'.");
        }

        if (!hasDaemonExe)
        {
            return new OperationOutcome(false, $"Bundle archive is missing required executable '{WindowsDaemonBinaryName}'.");
        }

        Directory.CreateDirectory(stagedBundleDir);
        var fullStagedRoot = Path.GetFullPath(stagedBundleDir);
        var fullStagedRootWithSep = fullStagedRoot.EndsWith(Path.DirectorySeparatorChar)
            ? fullStagedRoot
            : fullStagedRoot + Path.DirectorySeparatorChar;

        long totalExtractedBytes = 0;
        var manifestFiles = new List<string>(fileEntries.Count);

        foreach (var (entry, normalized) in fileEntries)
        {
            var relOsPath = normalized.Replace('/', Path.DirectorySeparatorChar);
            var destPath = Path.GetFullPath(Path.Combine(fullStagedRoot, relOsPath));
            if (!destPath.StartsWith(fullStagedRootWithSep, StringComparison.OrdinalIgnoreCase))
            {
                return new OperationOutcome(false, $"Archive rejected by Zip-Slip guard: resolved path escapes staging directory for '{entry.FullName}'.");
            }

            var parentDir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrWhiteSpace(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }

            var remainingBudget = MaxExtractedBundleBytes - totalExtractedBytes;
            if (remainingBudget < 0)
            {
                return new OperationOutcome(
                    false,
                    $"Archive rejected: extracted bundle size exceeds maximum allowed ({MaxExtractedBundleBytes} bytes).");
            }

            try
            {
                await using var entryStream = entry.Open();
                await using var outStream = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                var written = await CopyWithLimitAndCountAsync(entryStream, outStream, remainingBudget, ct).ConfigureAwait(false);
                totalExtractedBytes += written;
            }
            catch (InvalidOperationException ex)
            {
                return new OperationOutcome(false, $"Archive rejected: {ex.Message}");
            }

            manifestFiles.Add(normalized);
        }

        manifestFiles.Sort(StringComparer.OrdinalIgnoreCase);
        var manifestJson = JsonSerializer.Serialize(new BundleManifest(1, manifestFiles), BundleManifestJsonOptions);
        await File.WriteAllTextAsync(
            Path.Combine(fullStagedRoot, BundleManifestFileName),
            manifestJson,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            ct).ConfigureAwait(false);

        return new OperationOutcome(true);
    }

    internal static async Task<OperationOutcome> AtomicSwapDirectoryBundleAsync(
        string stagedBundleDir,
        string targetInstallDir,
        CancellationToken ct,
        Action<string>? beforeMoveStagedFile = null)
    {
        if (IsUnsafeBundleTargetDirectory(targetInstallDir))
        {
            return new OperationOutcome(false, $"Refusing to swap bundle into unsafe system/root directory '{targetInstallDir}'.");
        }

        var fullTargetDir = Path.GetFullPath(targetInstallDir);
        var fullTargetDirWithSep = fullTargetDir.EndsWith(Path.DirectorySeparatorChar)
            ? fullTargetDir
            : fullTargetDir + Path.DirectorySeparatorChar;
        var fullStagedDir = Path.GetFullPath(stagedBundleDir);

        var newManifestFiles = await ReadBundleManifestFilesAsync(Path.Combine(fullStagedDir, BundleManifestFileName), ct).ConfigureAwait(false);
        if (newManifestFiles is null || newManifestFiles.Count == 0)
        {
            return new OperationOutcome(false, $"Staged bundle is missing valid '{BundleManifestFileName}'.");
        }

        Directory.CreateDirectory(fullTargetDir);

        var swapId = Guid.NewGuid().ToString("N")[..12];
        var localStagingDir = Path.Combine(fullTargetDir, $".staging-{swapId}");
        var backupDir = Path.Combine(fullTargetDir, $".old-{swapId}");
        Directory.CreateDirectory(localStagingDir);
        Directory.CreateDirectory(backupDir);

        var movedToBackup = new List<string>();
        var movedToTarget = new List<string>();
        var swapped = false;

        try
        {
            // Stage all bundle files + manifest onto the SAME volume as targetInstallDir so File.Move is an atomic rename
            var stagedEntries = new List<string>(newManifestFiles.Count + 1);
            stagedEntries.AddRange(newManifestFiles);
            stagedEntries.Add(BundleManifestFileName);

            foreach (var rel in stagedEntries)
            {
                ct.ThrowIfCancellationRequested();
                var relOs = rel.Replace('/', Path.DirectorySeparatorChar);
                var src = Path.GetFullPath(Path.Combine(fullStagedDir, relOs));
                var dst = Path.GetFullPath(Path.Combine(localStagingDir, relOs));
                var dstParent = Path.GetDirectoryName(dst);
                if (!string.IsNullOrWhiteSpace(dstParent))
                {
                    Directory.CreateDirectory(dstParent);
                }

                File.Copy(src, dst, overwrite: true);
            }

            // Determine ONLY files owned by Haspra (previous manifest + colliding new bundle files + known legacy root files)
            var ownedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "haspra.exe",
                WindowsDaemonBinaryName,
                BundleManifestFileName
            };

            var previousManifestFiles = await ReadBundleManifestFilesAsync(
                Path.Combine(fullTargetDir, BundleManifestFileName),
                ct).ConfigureAwait(false);
            if (previousManifestFiles is not null)
            {
                foreach (var rel in previousManifestFiles)
                {
                    ownedPaths.Add(rel);
                }
            }

            foreach (var rel in newManifestFiles)
            {
                ownedPaths.Add(rel);
            }

            // Phase 1: Move existing Haspra-owned files into sibling .old-<guid> backup dir (never touching unrelated user files)
            foreach (var rel in ownedPaths)
            {
                ct.ThrowIfCancellationRequested();
                var relOs = rel.Replace('/', Path.DirectorySeparatorChar);
                var targetFile = Path.GetFullPath(Path.Combine(fullTargetDir, relOs));
                if (!targetFile.StartsWith(fullTargetDirWithSep, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!File.Exists(targetFile))
                {
                    continue;
                }

                var backupFile = Path.GetFullPath(Path.Combine(backupDir, relOs));
                var backupParent = Path.GetDirectoryName(backupFile);
                if (!string.IsNullOrWhiteSpace(backupParent))
                {
                    Directory.CreateDirectory(backupParent);
                }

                File.Move(targetFile, backupFile, overwrite: true);
                movedToBackup.Add(rel);
            }

            // Phase 2: Move staged new bundle files + new manifest into targetInstallDir
            foreach (var rel in stagedEntries)
            {
                ct.ThrowIfCancellationRequested();
                beforeMoveStagedFile?.Invoke(rel);

                var relOs = rel.Replace('/', Path.DirectorySeparatorChar);
                var stagedFile = Path.GetFullPath(Path.Combine(localStagingDir, relOs));
                var targetFile = Path.GetFullPath(Path.Combine(fullTargetDir, relOs));
                var targetParent = Path.GetDirectoryName(targetFile);
                if (!string.IsNullOrWhiteSpace(targetParent))
                {
                    Directory.CreateDirectory(targetParent);
                }

                File.Move(stagedFile, targetFile, overwrite: true);
                movedToTarget.Add(rel);
            }

            // Clean up any now-empty subdirectories left behind by removed previous-manifest files
            CleanupEmptyParentDirectories(fullTargetDir, movedToBackup);

            swapped = true;
            return new OperationOutcome(true);
        }
        catch (Exception ex)
        {
            // Full rollback: undo any newly moved files, then restore all backed-up files
            for (var i = movedToTarget.Count - 1; i >= 0; i--)
            {
                var relOs = movedToTarget[i].Replace('/', Path.DirectorySeparatorChar);
                var targetFile = Path.GetFullPath(Path.Combine(fullTargetDir, relOs));
                var stagedFile = Path.GetFullPath(Path.Combine(localStagingDir, relOs));
                try
                {
                    if (File.Exists(targetFile))
                    {
                        var stagedParent = Path.GetDirectoryName(stagedFile);
                        if (!string.IsNullOrWhiteSpace(stagedParent))
                        {
                            Directory.CreateDirectory(stagedParent);
                        }

                        File.Move(targetFile, stagedFile, overwrite: true);
                    }
                }
                catch
                {
                    try { if (File.Exists(targetFile)) File.Delete(targetFile); } catch { }
                }
            }

            for (var i = movedToBackup.Count - 1; i >= 0; i--)
            {
                var relOs = movedToBackup[i].Replace('/', Path.DirectorySeparatorChar);
                var backupFile = Path.GetFullPath(Path.Combine(backupDir, relOs));
                var targetFile = Path.GetFullPath(Path.Combine(fullTargetDir, relOs));
                try
                {
                    if (File.Exists(backupFile))
                    {
                        var targetParent = Path.GetDirectoryName(targetFile);
                        if (!string.IsNullOrWhiteSpace(targetParent))
                        {
                            Directory.CreateDirectory(targetParent);
                        }

                        File.Move(backupFile, targetFile, overwrite: true);
                    }
                }
                catch
                {
                    // Best-effort restore for remaining entries.
                }
            }

            CleanupEmptyParentDirectories(fullTargetDir, movedToTarget);
            return new OperationOutcome(false, $"Atomic bundle swap failed and was rolled back: {ex.Message}");
        }
        finally
        {
            DeleteDirectoryNoFollow(localStagingDir);
            if (swapped)
            {
                // Best-effort delete backup dir; on Windows, locked running CLI/daemon PE files in .old-<guid> are cleaned on next startup.
                DeleteDirectoryNoFollow(backupDir);
            }
            else
            {
                try
                {
                    if (Directory.Exists(backupDir) && !Directory.EnumerateFileSystemEntries(backupDir).Any())
                    {
                        Directory.Delete(backupDir, recursive: false);
                    }
                }
                catch { }
            }
        }
    }

    internal static void DeleteDirectoryNoFollow(
        string dirPath,
        Func<string, FileAttributes>? getAttributes = null,
        Action<string, bool>? deleteDirectory = null,
        Action<string>? deleteFile = null,
        Func<string, IEnumerable<string>>? enumerateEntries = null)
    {
        if (string.IsNullOrWhiteSpace(dirPath) || !Directory.Exists(dirPath))
        {
            return;
        }

        var attrReader = getAttributes ?? File.GetAttributes;
        var dirDeleter = deleteDirectory ?? Directory.Delete;
        var fileDeleter = deleteFile ?? File.Delete;
        var entryEnumerator = enumerateEntries ?? Directory.EnumerateFileSystemEntries;

        try
        {
            var rootAttrs = attrReader(dirPath);
            if ((rootAttrs & FileAttributes.ReparsePoint) != 0)
            {
                // Never recurse into a junction or directory symlink; remove only the reparse point itself.
                dirDeleter(dirPath, false);
                return;
            }

            var stack = new Stack<string>();
            var dirsToRemove = new List<string>();
            stack.Push(dirPath);

            while (stack.Count > 0)
            {
                var current = stack.Pop();
                dirsToRemove.Add(current);

                IEnumerable<string> entries;
                try
                {
                    entries = entryEnumerator(current);
                }
                catch
                {
                    continue;
                }

                foreach (var entry in entries)
                {
                    try
                    {
                        var attrs = attrReader(entry);
                        var isDir = (attrs & FileAttributes.Directory) != 0;
                        var isReparse = (attrs & FileAttributes.ReparsePoint) != 0;

                        if (isDir)
                        {
                            if (isReparse)
                            {
                                // Remove junction/symlink link itself without traversing into target directory.
                                dirDeleter(entry, false);
                            }
                            else
                            {
                                stack.Push(entry);
                            }
                        }
                        else
                        {
                            if (!isReparse && (attrs & FileAttributes.ReadOnly) != 0 && deleteFile is null)
                            {
                                File.SetAttributes(entry, attrs & ~FileAttributes.ReadOnly);
                            }

                            fileDeleter(entry);
                        }
                    }
                    catch
                    {
                        // Best-effort per entry; locked files will be cleaned on next startup.
                    }
                }
            }

            for (var i = dirsToRemove.Count - 1; i >= 0; i--)
            {
                try
                {
                    if (Directory.Exists(dirsToRemove[i]))
                    {
                        dirDeleter(dirsToRemove[i], false);
                    }
                }
                catch
                {
                    // Directory may still contain a locked file; cleaned on next startup.
                }
            }
        }
        catch
        {
            // Best-effort cleanup; never interrupt CLI or daemon execution.
        }
    }

    private static async Task<IReadOnlyList<string>?> ReadBundleManifestFilesAsync(string manifestPath, CancellationToken ct)
    {
        if (!File.Exists(manifestPath))
        {
            return null;
        }

        try
        {
            var json = await File.ReadAllTextAsync(manifestPath, ct).ConfigureAwait(false);
            var parsed = JsonSerializer.Deserialize<BundleManifest>(json, BundleManifestJsonOptions);
            if (parsed?.Files is null)
            {
                return null;
            }

            var valid = new List<string>(parsed.Files.Count);
            foreach (var raw in parsed.Files)
            {
                if (IsUnsafeArchiveEntryName(raw))
                {
                    continue;
                }

                var normalized = NormalizeArchiveEntryName(raw).TrimEnd('/');
                if (string.IsNullOrWhiteSpace(normalized) ||
                    HasUnsafeNormalizedSegments(normalized) ||
                    IsReservedBundlePath(normalized))
                {
                    continue;
                }

                valid.Add(normalized);
            }

            return valid;
        }
        catch
        {
            return null;
        }
    }

    private static bool HasUnsafeNormalizedSegments(string normalizedPath)
    {
        var segments = normalizedPath.Split('/');
        foreach (var segment in segments)
        {
            if (string.IsNullOrEmpty(segment) || segment is "." or "..")
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsReservedBundlePath(string normalizedPath)
    {
        if (string.Equals(normalizedPath, BundleManifestFileName, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var firstSegment = normalizedPath.Split('/')[0];
        return firstSegment.StartsWith(".old-", StringComparison.OrdinalIgnoreCase) ||
               firstSegment.StartsWith(".staging-", StringComparison.OrdinalIgnoreCase);
    }

    private static void CleanupEmptyParentDirectories(string rootDir, IEnumerable<string> relativePaths)
    {
        var fullRoot = Path.GetFullPath(rootDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var fullRootWithSep = fullRoot + Path.DirectorySeparatorChar;
        var candidateDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rel in relativePaths)
        {
            var fullFile = Path.GetFullPath(Path.Combine(fullRoot, rel.Replace('/', Path.DirectorySeparatorChar)));
            var dir = Path.GetDirectoryName(fullFile);
            while (!string.IsNullOrWhiteSpace(dir) &&
                   dir.StartsWith(fullRootWithSep, StringComparison.OrdinalIgnoreCase))
            {
                candidateDirs.Add(dir);
                dir = Path.GetDirectoryName(dir);
            }
        }

        foreach (var dir in candidateDirs.OrderByDescending(d => d.Length))
        {
            try
            {
                if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
                {
                    Directory.Delete(dir, recursive: false);
                }
            }
            catch
            {
                // Ignore non-empty or locked directories.
            }
        }
    }

    private static async Task<OperationOutcome> ExtractExactBinaryFromZipAsync(
        string zipPath,
        string expectedBinaryName,
        string stagedBinaryPath,
        CancellationToken ct)
    {
        await using var fs = File.OpenRead(zipPath);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false);

        ZipArchiveEntry? targetEntry = null;

        // Validate EVERY entry in archive before extracting (strict Zip-Slip guard)
        foreach (var entry in archive.Entries)
        {
            if (IsUnsafeArchiveEntryName(entry.FullName))
            {
                return new OperationOutcome(false, $"Archive rejected by Zip-Slip guard: unsafe entry '{entry.FullName}'.");
            }

            // Reject Unix symlinks inside ZIP archives
            var unixMode = (entry.ExternalAttributes >> 16) & 0xF000;
            if (unixMode == 0xA000)
            {
                return new OperationOutcome(false, $"Archive rejected: symbolic link entry '{entry.FullName}' is not permitted.");
            }

            var normalized = NormalizeArchiveEntryName(entry.FullName);
            if (string.Equals(normalized, expectedBinaryName, StringComparison.Ordinal))
            {
                if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
                {
                    return new OperationOutcome(false, $"Archive entry '{entry.FullName}' is a directory, expected binary file.");
                }

                if (targetEntry is not null)
                {
                    return new OperationOutcome(false, $"Archive contains duplicate '{expectedBinaryName}' entries.");
                }

                targetEntry = entry;
            }
        }

        if (targetEntry is null)
        {
            return new OperationOutcome(false, $"Archive did not contain expected binary '{expectedBinaryName}'.");
        }

        await using var entryStream = targetEntry.Open();
        await using var outStream = new FileStream(stagedBinaryPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        await CopyWithLimitAsync(entryStream, outStream, MaxArchiveBytes, ct).ConfigureAwait(false);

        return new OperationOutcome(true);
    }

    private static async Task<OperationOutcome> ExtractExactBinaryFromTarGzAsync(
        string tarGzPath,
        string expectedBinaryName,
        string stagedBinaryPath,
        CancellationToken ct)
    {
        await using var fs = File.OpenRead(tarGzPath);
        await using var gzip = new GZipStream(fs, CompressionMode.Decompress, leaveOpen: false);
        await using var reader = new TarReader(gzip, leaveOpen: false);

        var extracted = false;

        // Drain and inspect EVERY entry so trailing Zip-Slip entries are always caught before swap
        while (await reader.GetNextEntryAsync(copyData: false, ct).ConfigureAwait(false) is { } entry)
        {
            if (IsUnsafeArchiveEntryName(entry.Name))
            {
                return new OperationOutcome(false, $"Archive rejected by Zip-Slip guard: unsafe tar entry '{entry.Name}'.");
            }

            var normalized = NormalizeArchiveEntryName(entry.Name);
            if (!string.Equals(normalized, expectedBinaryName, StringComparison.Ordinal))
            {
                continue;
            }

            if (extracted)
            {
                return new OperationOutcome(false, $"Archive contains duplicate '{expectedBinaryName}' entries.");
            }

            if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile))
            {
                return new OperationOutcome(false, $"Archive entry '{entry.Name}' is not a regular file ({entry.EntryType}).");
            }

            if (entry.DataStream is null)
            {
                return new OperationOutcome(false, $"Archive entry '{entry.Name}' has no data stream.");
            }

            await using var outStream = new FileStream(stagedBinaryPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
            await CopyWithLimitAsync(entry.DataStream, outStream, MaxArchiveBytes, ct).ConfigureAwait(false);
            extracted = true;
        }

        return extracted
            ? new OperationOutcome(true)
            : new OperationOutcome(false, $"Archive did not contain expected binary '{expectedBinaryName}'.");
    }

    private static string NormalizeArchiveEntryName(string entryName)
    {
        var normalized = entryName.Replace('\\', '/');
        while (normalized.StartsWith("./", StringComparison.Ordinal))
        {
            normalized = normalized[2..];
        }

        return normalized;
    }

    private static async Task<OperationOutcome> AtomicSwapBinaryAsync(
        string stagedBinaryPath,
        string targetPath,
        bool allowMacOsCodesign,
        CancellationToken ct)
    {
        var targetDir = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrWhiteSpace(targetDir))
        {
            Directory.CreateDirectory(targetDir);
        }

        var siblingStagePath = $"{targetPath}.{Guid.NewGuid():N}.new";
        var isWindowsSwap = OperatingSystem.IsWindows() ||
                            targetPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);

        try
        {
            File.Copy(stagedBinaryPath, siblingStagePath, overwrite: true);

            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(
                    siblingStagePath,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                    UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                    UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            }

            if (allowMacOsCodesign && OperatingSystem.IsMacOS())
            {
                await TryAdHocCodesignMacOsAsync(siblingStagePath, ct).ConfigureAwait(false);
            }

            if (isWindowsSwap)
            {
                var backupPath = targetPath + ".old";
                if (File.Exists(backupPath))
                {
                    try { File.Delete(backupPath); } catch { }
                }

                if (File.Exists(backupPath))
                {
                    backupPath = $"{targetPath}.{Guid.NewGuid():N}.old";
                }

                var hadExisting = File.Exists(targetPath);
                if (hadExisting)
                {
                    File.Move(targetPath, backupPath, overwrite: true);
                }

                try
                {
                    File.Move(siblingStagePath, targetPath, overwrite: true);
                }
                catch (Exception ex)
                {
                    if (hadExisting && File.Exists(backupPath) && !File.Exists(targetPath))
                    {
                        try { File.Move(backupPath, targetPath, overwrite: true); } catch { }
                    }

                    return new OperationOutcome(false, $"Atomic binary swap failed and was rolled back: {ex.Message}");
                }
            }
            else
            {
                File.Move(siblingStagePath, targetPath, overwrite: true);
            }

            return new OperationOutcome(true);
        }
        catch (Exception ex)
        {
            return new OperationOutcome(false, $"Failed to replace binary '{targetPath}': {ex.Message}");
        }
        finally
        {
            try { if (File.Exists(siblingStagePath)) File.Delete(siblingStagePath); } catch { }
        }
    }

    private static async Task TryAdHocCodesignMacOsAsync(string binaryPath, CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "codesign",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("--force");
            psi.ArgumentList.Add("--sign");
            psi.ArgumentList.Add("-");
            psi.ArgumentList.Add(binaryPath);

            using var proc = Process.Start(psi);
            if (proc is null) return;
            proc.StandardInput.Close();
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(15));
            await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch
        {
            // Best-effort ad-hoc codesign on macOS
        }
    }

    private static string? ResolveTargetExecutablePath(string? overridePath, out string error)
    {
        error = string.Empty;
        if (!string.IsNullOrWhiteSpace(overridePath))
        {
            return Path.GetFullPath(overridePath.Trim());
        }

        var current = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(current))
        {
            error = "Could not determine current executable path for self-update.";
            return null;
        }

        var exeName = Path.GetFileName(current);
        if (string.Equals(exeName, "dotnet", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(exeName, "dotnet.exe", StringComparison.OrdinalIgnoreCase))
        {
            error = "Self-update is only supported for standalone published 'haspra' binaries (not 'dotnet run').";
            return null;
        }

        return current;
    }

    private static bool TryParseArgs(string[] args, out ParsedArgs parsed, out string error)
    {
        parsed = new ParsedArgs();
        error = string.Empty;

        var startIndex = args.Length > 0 && string.Equals(args[0].Trim(), "update", StringComparison.OrdinalIgnoreCase)
            ? 1
            : 0;

        for (var i = startIndex; i < args.Length; i++)
        {
            var arg = args[i].Trim();
            if (arg is "--help" or "-h")
            {
                parsed.ShowHelp = true;
                return true;
            }

            if (string.Equals(arg, "--check", StringComparison.OrdinalIgnoreCase))
            {
                parsed.CheckOnly = true;
                continue;
            }

            if (string.Equals(arg, "--restart", StringComparison.OrdinalIgnoreCase))
            {
                parsed.RestartService = true;
                continue;
            }

            if (string.Equals(arg, "--no-restart", StringComparison.OrdinalIgnoreCase))
            {
                parsed.NoRestart = true;
                continue;
            }

            if (string.Equals(arg, "--sync-clients", StringComparison.OrdinalIgnoreCase))
            {
                parsed.SyncClients = true;
                continue;
            }

            if (string.Equals(arg, "--version", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= args.Length)
                {
                    error = "Missing value for --version.";
                    return false;
                }

                parsed.RequestedVersion = args[++i].Trim();
                continue;
            }

            if (arg.StartsWith("--version=", StringComparison.OrdinalIgnoreCase))
            {
                parsed.RequestedVersion = arg["--version=".Length..].Trim();
                continue;
            }

            error = $"Unknown option for 'update': '{arg}'.";
            return false;
        }

        if (parsed.RestartService && parsed.NoRestart)
        {
            error = "Options '--restart' and '--no-restart' cannot be combined.";
            return false;
        }

        return true;
    }

    private static void WriteUsage(TextWriter writer)
    {
        writer.WriteLine("Usage: haspra update [options]");
        writer.WriteLine("Options:");
        writer.WriteLine("  --check              Check latest GitHub Release without downloading");
        writer.WriteLine("  --version <vX.Y.Z>   Install a specific release version");
        writer.WriteLine("  --restart            Restart installed background service (even if already up to date; verbose if none installed)");
        writer.WriteLine("  --no-restart         Skip automatic background service restart after updating");
        writer.WriteLine("  --sync-clients       Opt-in: refresh Haspra-managed IDE client packs after updating");
        writer.WriteLine("Environment (optional, for private repositories):");
        writer.WriteLine("  HASPRA_GITHUB_TOKEN, GITHUB_TOKEN, or GH_TOKEN");
        writer.WriteLine("                       Fine-grained GitHub PAT with 'Contents: Read-only' permission");
    }
}
