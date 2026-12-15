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
    [InlineData("keys/id_rsa")]
    [InlineData("keys/id_ed25519.pub")]
    [InlineData("appsettings.Secrets.json")]
    [InlineData("secrets.dat")]
    [InlineData("credentials.json")]
    [InlineData("rclone.conf")]
    [InlineData(".npmrc")]
    [InlineData(".pypirc")]
    public void ResolveAndValidatePath_BlocksHardSecretDenylistCaseInsensitive(string secretPath)
    {
        var result = _guard.ResolveAndValidatePath(_fixture.WorkspaceDir, secretPath, allowNonExistentTarget: true);
        Assert.False(result.IsAllowed);
        Assert.Equal(HaspraErrorCodes.SecretDenied, result.Error!.ErrorCode);
    }

    [Fact]
    public void ValidateWorkspaceRootPath_BlocksSelfDataDirAndDriveRoot()
    {
        var selfResult = _guard.ValidateWorkspaceRootPath(_paths.DataDirectory);
        Assert.False(selfResult.IsAllowed);
        Assert.Equal(HaspraErrorCodes.PathEscape, selfResult.Error!.ErrorCode);

        var rootCandidate = OperatingSystem.IsWindows() ? @"C:\" : "/";
        var rootResult = _guard.ValidateWorkspaceRootPath(rootCandidate);
        Assert.False(rootResult.IsAllowed);
        Assert.Equal(HaspraErrorCodes.PathEscape, rootResult.Error!.ErrorCode);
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
    public void OutputRedactor_ScrubsTokensBearerAndPrivateKeys()
    {
        var redactor = new OutputRedactor();
        var raw = """
            Token: haspra_live_AbCdEf1234567890_xyz
            OAuth: haspra_at_99887766554433221100
            Authorization: Bearer secret-jwt-token-here
            -----BEGIN RSA PRIVATE KEY-----
            MIIEowIBAAKCAQEA1234567890
            -----END RSA PRIVATE KEY-----
            """;

        var redacted = redactor.Redact(raw);
        Assert.DoesNotContain("haspra_live_", redacted);
        Assert.DoesNotContain("haspra_at_", redacted);
        Assert.DoesNotContain("secret-jwt-token-here", redacted);
        Assert.DoesNotContain("MIIEowIBAAKCAQEA1234567890", redacted);
        Assert.Contains("[REDACTED]", redacted);
    }

    public void Dispose() => _fixture.Dispose();
}
