using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Haspra.Core.Common;
using Haspra.Security;
using Xunit;

namespace Haspra.Tests;

public sealed class PathAndSecretGuardTests : IDisposable
{
    private readonly TestWorkspaceFixture _fixture = new();
    private readonly HaspraPathProvider _paths;
    private readonly WorkspacePathGuard _guard;

    public PathAndSecretGuardTests()
    {
        _paths = new HaspraPathProvider(_fixture.DataDir);
        _guard = new WorkspacePathGuard(_paths);
    }

    [Theory]
    [InlineData("../outside.txt")]
    [InlineData("src/../../outside.txt")]
    [InlineData(@"\\server\share\file.txt")]
    [InlineData(@"\\?\C:\Temp\file.txt")]
    [InlineData(@"\\.\COM1")]
    [InlineData("src/file.txt:ads")]
    [InlineData("CON")]
    [InlineData("src/NUL.txt")]
    [InlineData("src/COM1")]
    [InlineData("src/trailing.")]
    [InlineData("src/trailing ")]
    public void ResolveAndValidatePath_RejectsPathEscapeAndWindowsTraps(string badPath)
    {
        var result = _guard.ResolveAndValidatePath(_fixture.WorkspaceDir, badPath, allowNonExistentTarget: true);
        Assert.False(result.IsAllowed);
        Assert.Equal(HaspraErrorCodes.PathEscape, result.Error!.ErrorCode);
    }

    [Theory]
    [InlineData(".git/config")]
    [InlineData(".GIT/HEAD")]
    [InlineData("sub/.git")]
    [InlineData(".env")]
    [InlineData(".ENV.production")]
    [InlineData("certs/server.KEY")]
    [InlineData("certs/ca.pem")]
    [InlineData("certs/bundle.pfx")]
    [InlineData("certs/client.P12")]
    [InlineData("certs/trust.jks")]
    [InlineData("vault/passwords.kdbx")]
    [InlineData("keys/id_rsa")]
    [InlineData("keys/id_ed25519.pub")]
    [InlineData("appsettings.Secrets.json")]
    [InlineData("Appsettings.Secrets.Json")]
    [InlineData("secrets.dat")]
    [InlineData("credentials.json")]
    [InlineData("oauth_creds.json")]
    [InlineData(".gemini/OAUTH_CREDS.JSON")]
    [InlineData("google_accounts.json")]
    [InlineData("sub/Google_Accounts.json")]
    [InlineData("rclone.conf")]
    [InlineData(".npmrc")]
    [InlineData(".pypirc")]
    public void ResolveAndValidatePath_BlocksHardSecretDenylistCaseInsensitive(string secretPath)
    {
        var result = _guard.ResolveAndValidatePath(_fixture.WorkspaceDir, secretPath, allowNonExistentTarget: true);
        Assert.False(result.IsAllowed);
        Assert.Equal(HaspraErrorCodes.SecretDenied, result.Error!.ErrorCode);
        Assert.Equal(2, result.Error.Gate);
    }

    [Fact]
    public void HardSecretDenylistPatterns_IncludesGeminiOAuthCredentialFiles()
    {
        Assert.Contains("oauth_creds.json", _guard.HardSecretDenylistPatterns);
        Assert.Contains("google_accounts.json", _guard.HardSecretDenylistPatterns);
    }

    [Fact]
    public void ResolveAndValidatePath_BlocksRealDotGitWorktreeFileOnDisk()
    {
        var worktreeDotGit = Path.Combine(_fixture.WorkspaceDir, ".git");
        File.WriteAllText(worktreeDotGit, "gitdir: ../.git/worktrees/feature");

        var result = _guard.ResolveAndValidatePath(_fixture.WorkspaceDir, ".git", allowNonExistentTarget: false);
        Assert.False(result.IsAllowed);
        Assert.Equal(HaspraErrorCodes.SecretDenied, result.Error!.ErrorCode);
    }

    [Fact]
    public void ResolveAndValidatePath_BlocksIntermediateDirectorySymlinkOrJunctionEscape_ExistingAndCreate()
    {
        var outsideDir = Path.Combine(_fixture.TempRoot, "outside-secret");
        Directory.CreateDirectory(outsideDir);
        File.WriteAllText(Path.Combine(outsideDir, "secret.txt"), "top-secret");

        var linkDir = Path.Combine(_fixture.WorkspaceDir, "linked_out");
        CreateDirectoryLinkOrJunction(linkDir, outsideDir);

        // 1. Existing file inside linked external directory -> PATH_ESCAPE
        var existingRes = _guard.ResolveAndValidatePath(_fixture.WorkspaceDir, "linked_out/secret.txt", allowNonExistentTarget: false);
        Assert.False(existingRes.IsAllowed);
        Assert.Equal(HaspraErrorCodes.PathEscape, existingRes.Error!.ErrorCode);

        // 2. Non-existent create target under linked external directory -> PATH_ESCAPE
        var createRes = _guard.ResolveAndValidatePath(_fixture.WorkspaceDir, "linked_out/sub/newfile.txt", allowNonExistentTarget: true);
        Assert.False(createRes.IsAllowed);
        Assert.Equal(HaspraErrorCodes.PathEscape, createRes.Error!.ErrorCode);
    }

    [Theory]
    [InlineData("/var/folders/x", "/private/var/folders/x")]
    [InlineData("/tmp/demo", "/private/tmp/demo")]
    [InlineData("/Var/folders/x", "/private/var/folders/x")]
    [InlineData("/TMP/demo", "/private/tmp/demo")]
    [InlineData("/var", "/private/var")]
    [InlineData("/tmp", "/private/tmp")]
    public void CanonicalizeMacOsSystemPrefix_NormalizesVarAndTmpCaseInsensitively(string input, string expected)
    {
        var actual = WorkspacePathGuard.CanonicalizeMacOsSystemPrefix(input, isMacOs: true);
        Assert.Equal(expected, actual);

        // No-op when not macOS
        Assert.Equal(input, WorkspacePathGuard.CanonicalizeMacOsSystemPrefix(input, isMacOs: false));
    }

    [Fact]
    public void ValidateWorkspaceRootPath_BlocksSelfDataDirAncestorSensitiveDirsAndSystemDirs()
    {
        // Self data & cache dirs
        Assert.False(_guard.ValidateWorkspaceRootPath(_paths.DataDirectory).IsAllowed);
        Assert.False(_guard.ValidateWorkspaceRootPath(_paths.CacheDirectory).IsAllowed);

        // Bidirectional: parent enclosing DataDirectory must also be rejected!
        var parentEnclosingData = _guard.ValidateWorkspaceRootPath(_fixture.TempRoot);
        Assert.False(parentEnclosingData.IsAllowed);
        Assert.Equal(HaspraErrorCodes.PathEscape, parentEnclosingData.Error!.ErrorCode);

        // User sensitive dirs (~/.ssh, ~/.gnupg, ~/.aws, and user home enclosing them)
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(home))
        {
            Assert.False(_guard.ValidateWorkspaceRootPath(home).IsAllowed);
            Assert.False(_guard.ValidateWorkspaceRootPath(Path.Combine(home, ".ssh")).IsAllowed);
            Assert.False(_guard.ValidateWorkspaceRootPath(Path.Combine(home, ".gnupg")).IsAllowed);
            Assert.False(_guard.ValidateWorkspaceRootPath(Path.Combine(home, ".aws")).IsAllowed);
        }

        // Drive root / filesystem root
        var rootCandidate = OperatingSystem.IsWindows() ? @"C:\" : "/";
        Assert.False(_guard.ValidateWorkspaceRootPath(rootCandidate).IsAllowed);

        // OS system dir
        var sysDir = OperatingSystem.IsWindows() ? @"C:\Windows" : "/etc";
        Assert.False(_guard.ValidateWorkspaceRootPath(sysDir).IsAllowed);
    }

    [Fact]
    public void NestedGitIgnoreMatcher_RespectsNestedRulesAndNegation()
    {
        File.WriteAllText(Path.Combine(_fixture.WorkspaceDir, ".gitignore"), "*.log\n!important.log\nbuild/\n");
        var subDir = Path.Combine(_fixture.WorkspaceDir, "packages", "web");
        Directory.CreateDirectory(subDir);
        File.WriteAllText(Path.Combine(subDir, ".gitignore"), "dist/\n");

        var matcher = new NestedGitIgnoreMatcher();
        Assert.True(matcher.IsIgnored(_fixture.WorkspaceDir, "debug.log", isDirectory: false));
        Assert.False(matcher.IsIgnored(_fixture.WorkspaceDir, "important.log", isDirectory: false));
        Assert.True(matcher.IsIgnored(_fixture.WorkspaceDir, "build/output.dll", isDirectory: false));
        Assert.True(matcher.IsIgnored(_fixture.WorkspaceDir, "packages/web/dist/app.js", isDirectory: false));
        Assert.False(matcher.IsIgnored(_fixture.WorkspaceDir, "packages/web/src/app.ts", isDirectory: false));

        var stats = matcher.GetStats(_fixture.WorkspaceDir);
        Assert.Equal(2, stats.FileCount);
        Assert.True(stats.RuleCount >= 4);
    }

    [Fact]
    public void NestedGitIgnoreMatcher_SkipsOversizedGitIgnoreFile_Over256KiB()
    {
        var oversizedBuilder = new StringBuilder(NestedGitIgnoreMatcher.MaxGitIgnoreFileBytes + 4096);
        oversizedBuilder.AppendLine("*.huge");
        while (oversizedBuilder.Length <= NestedGitIgnoreMatcher.MaxGitIgnoreFileBytes + 1024)
        {
            oversizedBuilder.AppendLine("# padding comment line to exceed 256 KiB per-file limit");
        }

        File.WriteAllText(Path.Combine(_fixture.WorkspaceDir, ".gitignore"), oversizedBuilder.ToString());

        var subDir = Path.Combine(_fixture.WorkspaceDir, "packages", "web");
        Directory.CreateDirectory(subDir);
        File.WriteAllText(Path.Combine(subDir, ".gitignore"), "dist/\n*.tmp\n");

        var matcher = new NestedGitIgnoreMatcher();
        Assert.False(matcher.IsIgnored(_fixture.WorkspaceDir, "artifact.huge", isDirectory: false));
        Assert.True(matcher.IsIgnored(_fixture.WorkspaceDir, "packages/web/dist/app.js", isDirectory: false));
        Assert.True(matcher.IsIgnored(_fixture.WorkspaceDir, "packages/web/cache.tmp", isDirectory: false));

        var stats = matcher.GetStats(_fixture.WorkspaceDir);
        Assert.Equal(1, stats.FileCount);
        Assert.Equal(2, stats.RuleCount);
    }

    [Fact]
    public void NestedGitIgnoreMatcher_EnforcesMax4000RulesPerWorkspace()
    {
        var rootRules = new StringBuilder();
        for (var i = 0; i < 4200; i++)
        {
            rootRules.Append("r").Append(i.ToString("0000")).AppendLine(".log");
        }

        File.WriteAllText(Path.Combine(_fixture.WorkspaceDir, ".gitignore"), rootRules.ToString());

        var subDir = Path.Combine(_fixture.WorkspaceDir, "sub");
        Directory.CreateDirectory(subDir);
        File.WriteAllText(Path.Combine(subDir, ".gitignore"), "extra.log\n");

        var matcher = new NestedGitIgnoreMatcher();
        var sw = Stopwatch.StartNew();
        var stats = matcher.GetStats(_fixture.WorkspaceDir);
        sw.Stop();

        Assert.Equal(NestedGitIgnoreMatcher.MaxRulesPerWorkspace, stats.RuleCount);
        Assert.Equal(1, stats.FileCount);
        Assert.True(matcher.IsIgnored(_fixture.WorkspaceDir, "r0000.log", isDirectory: false));
        Assert.True(matcher.IsIgnored(_fixture.WorkspaceDir, "r3999.log", isDirectory: false));
        Assert.False(matcher.IsIgnored(_fixture.WorkspaceDir, "r4000.log", isDirectory: false));
        Assert.False(matcher.IsIgnored(_fixture.WorkspaceDir, "sub/extra.log", isDirectory: false));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"Compiling 4000 rules took too long: {sw.Elapsed}");
    }

    [Fact]
    public void OutputRedactor_ScrubsAllTokenTypesBearerAndPrivateKeys()
    {
        var redactor = new OutputRedactor();
        var raw = """
            PAT: haspra_live_AbCdEf1234567890_xyz
            Access: haspra_at_99887766554433221100
            Refresh: haspra_rt_11223344556677889900
            Secret: haspra_secret_SuperSecretClientValue_42
            Code: haspra_code_AuthCodeSecretValue_77
            Poll: haspra_poll_PollCookieSecretValue_88
            Authorization: Bearer secret-jwt-token-here
            -----BEGIN RSA PRIVATE KEY-----
            MIIEowIBAAKCAQEA1234567890
            -----END RSA PRIVATE KEY-----
            """;

        var redacted = redactor.Redact(raw);
        Assert.DoesNotContain("haspra_live_", redacted);
        Assert.DoesNotContain("haspra_at_", redacted);
        Assert.DoesNotContain("haspra_rt_", redacted);
        Assert.DoesNotContain("haspra_secret_", redacted);
        Assert.DoesNotContain("haspra_code_", redacted);
        Assert.DoesNotContain("haspra_poll_", redacted);
        Assert.DoesNotContain("secret-jwt-token-here", redacted);
        Assert.DoesNotContain("MIIEowIBAAKCAQEA1234567890", redacted);
        Assert.Contains("[REDACTED]", redacted);
    }

    [Fact]
    public void OutputRedactor_ScrubsVaultraCompanionTokenPrefixes()
    {
        var redactor = new OutputRedactor();
        string[] prefixes = ["live", "at", "rt", "sec", "code", "sess", "poll"];
        var lines = prefixes.Select(p => $"{p}: vlt_{p}_syntheticTestValue1234567890");
        var raw = string.Join("\n", lines);

        var redacted = redactor.Redact(raw);
        foreach (var p in prefixes)
        {
            Assert.DoesNotContain($"vlt_{p}_", redacted, StringComparison.Ordinal);
        }

        Assert.Contains("[REDACTED]", redacted, StringComparison.Ordinal);
    }

    [Fact]
    public void OutputRedactor_ScrubsMuaraCompanionTokenPrefixes()
    {
        var redactor = new OutputRedactor();
        string[] prefixes = ["live", "at", "rt", "sec", "code", "sess", "poll"];
        var lines = prefixes.Select(p => $"{p}: {string.Concat("mur_", p, "_syntheticTestValue1234567890")}");
        var raw = string.Join("\n", lines);

        var redacted = redactor.Redact(raw);
        foreach (var p in prefixes)
        {
            Assert.DoesNotContain($"mur_{p}_", redacted, StringComparison.Ordinal);
        }

        Assert.Contains("[REDACTED]", redacted, StringComparison.Ordinal);
    }

    [Fact]
    public void OutputRedactor_ManyUnclosedPrivateKeyHeaders_RunsLinearTime_AndScrubsAllHeaders()
    {
        var redactor = new OutputRedactor();
        var sb = new StringBuilder();
        for (var i = 0; i < 1000; i++)
        {
            sb.AppendLine("-----BEGIN PRIVATE KEY-----");
        }

        sb.AppendLine("Token: haspra_live_LinearCheck99887766");
        sb.AppendLine("Authorization   :   Bearer   linear-bearer-secret-token");
        sb.AppendLine("-----BEGIN RSA PRIVATE KEY-----");
        sb.AppendLine("MIIEowIBAAKCAQEA9876543210");
        sb.AppendLine("-----END RSA PRIVATE KEY-----");

        var sw = Stopwatch.StartNew();
        var redacted = redactor.Redact(sb.ToString());
        sw.Stop();

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"OutputRedactor took too long: {sw.Elapsed}");
        Assert.DoesNotContain("-----BEGIN", redacted);
        Assert.DoesNotContain("PRIVATE KEY", redacted);
        Assert.DoesNotContain("haspra_live_", redacted);
        Assert.DoesNotContain("linear-bearer-secret-token", redacted);
        Assert.DoesNotContain("MIIEowIBAAKCAQEA9876543210", redacted);
        Assert.Contains("[REDACTED]", redacted);
    }

    [Fact]
    public void OutputRedactor_OversizedPrivateKeyBodyBeyond64KiB_StillScrubsHeaderWithoutHang()
    {
        var redactor = new OutputRedactor();
        var oversizedBody = new string('A', 70 * 1024);
        var payload = $"-----BEGIN RSA PRIVATE KEY-----\n{oversizedBody}\n-----END RSA PRIVATE KEY-----\n";

        var sw = Stopwatch.StartNew();
        var redacted = redactor.Redact(payload);
        sw.Stop();

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"OutputRedactor took too long: {sw.Elapsed}");
        Assert.DoesNotContain("-----BEGIN RSA PRIVATE KEY-----", redacted);
        Assert.Contains("[REDACTED]", redacted);
    }


    [Fact]
    public void ResolveAndValidatePath_RejectsDanglingSymlink_WhenAllowNonExistentTargetIsFalse()
    {
        var danglingLink = Path.Combine(_fixture.WorkspaceDir, "dangling-link.txt");
        var missingTarget = Path.Combine(_fixture.WorkspaceDir, "does-not-exist-yet.txt");

        try
        {
            File.CreateSymbolicLink(danglingLink, missingTarget);
        }
        catch
        {
            // Skip if OS/user policy prohibits file symlinks in unprivileged test runner
            return;
        }

        var readRes = _guard.ResolveAndValidatePath(_fixture.WorkspaceDir, "dangling-link.txt", allowNonExistentTarget: false);
        Assert.False(readRes.IsAllowed);
        Assert.Equal(HaspraErrorCodes.PathEscape, readRes.Error!.ErrorCode);

        var createRes = _guard.ResolveAndValidatePath(_fixture.WorkspaceDir, "dangling-link.txt", allowNonExistentTarget: true);
        Assert.True(createRes.IsAllowed);
    }

    [Fact]
    public void ResolveAndValidatePath_Windows83ShortNameForSecretFile_ReturnsSecretDenied()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var secretPath = Path.Combine(_fixture.WorkspaceDir, "appsettings.Secrets.json");
        File.WriteAllText(secretPath, "{\"secret\":true}");

        var buf = new char[1024];
        var len = GetShortPathNameW(secretPath, buf, (uint)buf.Length);
        if (len == 0 || len >= buf.Length)
        {
            return;
        }

        var shortFullPath = new string(buf, 0, (int)len);
        var shortFileName = Path.GetFileName(shortFullPath);
        if (string.Equals(shortFileName, "appsettings.Secrets.json", StringComparison.OrdinalIgnoreCase))
        {
            // Volume has 8.3 short name generation disabled; skip cleanly
            return;
        }

        var res = _guard.ResolveAndValidatePath(_fixture.WorkspaceDir, shortFileName, allowNonExistentTarget: false);
        Assert.False(res.IsAllowed);
        Assert.Equal(HaspraErrorCodes.SecretDenied, res.Error!.ErrorCode);
    }

    [Fact]
    public void ResolveAndValidatePath_Windows83ShortNameParentDirWithNonExistentTarget_ReturnsSecretDenied()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var dotGitDir = Path.Combine(_fixture.WorkspaceDir, ".git");
        Directory.CreateDirectory(dotGitDir);

        var buf = new char[1024];
        var len = GetShortPathNameW(dotGitDir, buf, (uint)buf.Length);
        if (len == 0 || len >= buf.Length)
        {
            return;
        }

        var shortFullPath = new string(buf, 0, (int)len);
        var shortDirName = Path.GetFileName(shortFullPath);
        if (string.Equals(shortDirName, ".git", StringComparison.OrdinalIgnoreCase))
        {
            // Volume has 8.3 short name generation disabled; skip cleanly
            return;
        }

        var directLeafRes = _guard.ResolveAndValidatePath(
            _fixture.WorkspaceDir,
            $"{shortDirName}/newfile.txt",
            allowNonExistentTarget: true);
        Assert.False(directLeafRes.IsAllowed);
        Assert.Equal(HaspraErrorCodes.SecretDenied, directLeafRes.Error!.ErrorCode);

        var nestedLeafRes = _guard.ResolveAndValidatePath(
            _fixture.WorkspaceDir,
            $"{shortDirName}/hooks/pre-commit",
            allowNonExistentTarget: true);
        Assert.False(nestedLeafRes.IsAllowed);
        Assert.Equal(HaspraErrorCodes.SecretDenied, nestedLeafRes.Error!.ErrorCode);
    }

    [Fact]
    public void ExpandWindowsLongPathWithResolver_WalksUpAncestorsForNonExistentNestedTarget()
    {
        var baseDir = Path.Combine(_fixture.WorkspaceDir, "GIT~1");
        var expandedBaseDir = Path.Combine(_fixture.WorkspaceDir, ".git");
        var nonExistentTarget = Path.Combine(baseDir, "hooks", "pre-commit");

        var expanded = WorkspacePathGuard.ExpandWindowsLongPathWithResolver(
            nonExistentTarget,
            candidate => string.Equals(candidate, baseDir, StringComparison.OrdinalIgnoreCase)
                ? expandedBaseDir
                : null);

        Assert.Equal(Path.Combine(expandedBaseDir, "hooks", "pre-commit"), expanded);
        Assert.True(_guard.IsSecretPath(Path.GetRelativePath(_fixture.WorkspaceDir, expanded)));
    }

    [Fact]
    public void ValidateWorkspaceRootPathWithLongPathResolver_BlocksShortPathExpandingToProtectedOrSelfDataDirectory()
    {
        var shortCandidate = Path.Combine(_fixture.TempRoot, "SHORT~1");

        // 1. Short-path root expanding to Haspra DataDirectory -> PATH_ESCAPE (Gate 2)
        var dataRes = _guard.ValidateWorkspaceRootPathWithLongPathResolver(
            shortCandidate,
            candidate => string.Equals(candidate, shortCandidate, StringComparison.OrdinalIgnoreCase)
                ? _paths.DataDirectory
                : null);
        Assert.False(dataRes.IsAllowed);
        Assert.Equal(HaspraErrorCodes.PathEscape, dataRes.Error!.ErrorCode);
        Assert.Equal(2, dataRes.Error.Gate);

        // 2. Short-path root expanding to Haspra CacheDirectory -> PATH_ESCAPE (Gate 2)
        var cacheRes = _guard.ValidateWorkspaceRootPathWithLongPathResolver(
            shortCandidate,
            candidate => string.Equals(candidate, shortCandidate, StringComparison.OrdinalIgnoreCase)
                ? _paths.CacheDirectory
                : null);
        Assert.False(cacheRes.IsAllowed);
        Assert.Equal(HaspraErrorCodes.PathEscape, cacheRes.Error!.ErrorCode);
        Assert.Equal(2, cacheRes.Error.Gate);

        // 3. Short-path root expanding to ~/.ssh -> PATH_ESCAPE (Gate 2)
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(home))
        {
            var sshDir = Path.Combine(home, ".ssh");
            var sshRes = _guard.ValidateWorkspaceRootPathWithLongPathResolver(
                shortCandidate,
                candidate => string.Equals(candidate, shortCandidate, StringComparison.OrdinalIgnoreCase)
                    ? sshDir
                    : null);
            Assert.False(sshRes.IsAllowed);
            Assert.Equal(HaspraErrorCodes.PathEscape, sshRes.Error!.ErrorCode);
            Assert.Equal(2, sshRes.Error.Gate);
        }

        // 4. Short-path root expanding to OS protected system directory -> PATH_ESCAPE (Gate 2)
        var sysDir = OperatingSystem.IsWindows() ? @"C:\Windows" : "/etc";
        var sysRes = _guard.ValidateWorkspaceRootPathWithLongPathResolver(
            shortCandidate,
            candidate => string.Equals(candidate, shortCandidate, StringComparison.OrdinalIgnoreCase)
                ? sysDir
                : null);
        Assert.False(sysRes.IsAllowed);
        Assert.Equal(HaspraErrorCodes.PathEscape, sysRes.Error!.ErrorCode);
        Assert.Equal(2, sysRes.Error.Gate);

        // 5. Short-path root expanding to raw drive/filesystem root -> PATH_ESCAPE (Gate 2)
        var rootDir = OperatingSystem.IsWindows() ? @"C:\" : "/";
        var rootRes = _guard.ValidateWorkspaceRootPathWithLongPathResolver(
            shortCandidate,
            candidate => string.Equals(candidate, shortCandidate, StringComparison.OrdinalIgnoreCase)
                ? rootDir
                : null);
        Assert.False(rootRes.IsAllowed);
        Assert.Equal(HaspraErrorCodes.PathEscape, rootRes.Error!.ErrorCode);
        Assert.Equal(2, rootRes.Error.Gate);

        // 6. Short-path root expanding to safe workspace directory -> Allowed with expanded path
        var safeRes = _guard.ValidateWorkspaceRootPathWithLongPathResolver(
            shortCandidate,
            candidate => string.Equals(candidate, shortCandidate, StringComparison.OrdinalIgnoreCase)
                ? _fixture.WorkspaceDir
                : null);
        Assert.True(safeRes.IsAllowed, safeRes.Error?.Message);
        Assert.Equal(Path.GetFullPath(_fixture.WorkspaceDir), safeRes.ResolvedFullPath);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetShortPathNameW(string lpszLongPath, [Out] char[] lpszShortPath, uint cchBuffer);

    private static void CreateDirectoryLinkOrJunction(string linkPath, string targetDir)
    {
        try
        {
            Directory.CreateSymbolicLink(linkPath, targetDir);
        }
        catch when (OperatingSystem.IsWindows())
        {
            // Fallback to NTFS Directory Junction (does not require Administrator / Developer Mode on Windows)
            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("/c");
            psi.ArgumentList.Add("mklink");
            psi.ArgumentList.Add("/J");
            psi.ArgumentList.Add(linkPath);
            psi.ArgumentList.Add(targetDir);

            using var proc = Process.Start(psi)!;
            proc.WaitForExit(5000);
            Assert.Equal(0, proc.ExitCode);
        }
    }

    public void Dispose() => _fixture.Dispose();
}
