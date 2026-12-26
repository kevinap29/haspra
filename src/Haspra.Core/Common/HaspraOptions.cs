using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace Haspra.Core.Common;

public sealed class HaspraOptions
{
    public const string SectionName = "Haspra";

    public int McpPort { get; set; } = 5100;
    public int AdminPort { get; set; } = 5101;
    public string PublicMcpUrl { get; set; } = "http://127.0.0.1:5100/mcp";
    public List<string> AllowedHosts { get; set; } = ["127.0.0.1", "localhost"];
    public List<string> AllowedOrigins { get; set; } = [];
    public List<string> AllowedAdminHosts { get; set; } = ["127.0.0.1:5101", "localhost:5101", "[::1]:5101"];
    /// <summary>
    /// Trust CF-Connecting-IP header when the direct TCP peer is loopback (Cloudflare Tunnel).
    /// Set to false when running behind Caddy/Nginx that does not strip client-supplied CF-Connecting-IP headers.
    /// </summary>
    public bool TrustCloudflareHeaders { get; set; } = true;
    public string? SdlcBundlePath { get; set; }
    /// <summary>
    /// Enables the built-in embedded SDLC pack (agents, rules, skills, and native C# guardrails)
    /// when <see cref="SdlcBundlePath"/> is unset. Nullable for strict non-breaking upgrades (Option 1A):
    /// existing configs omitting this key preserve SilentSkip until explicitly enabled; new installs
    /// via <c>haspra init</c> / <c>haspra setup</c> write <c>true</c>.
    /// </summary>
    public bool? UseBuiltInSdlcPack { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsBuiltInSdlcPackEffective =>
        string.IsNullOrWhiteSpace(SdlcBundlePath) && UseBuiltInSdlcPack == true;
    public int ApprovalTimeoutSeconds { get; set; } = 75;
    public int MaxPendingApprovals { get; set; } = 20;
    public int SessionRuleTtlMinutes { get; set; } = 60;
    public int AutoApproveFullTtlMinutes { get; set; } = 30;
    public long MaxRequestBodyBytes { get; set; } = 2 * 1024 * 1024;
    public OAuthOptions OAuth { get; set; } = new();
    public RunChecksOptions RunChecks { get; set; } = new();
    public SpillCacheOptions SpillCache { get; set; } = new();
    public LoopBreakerOptions LoopBreaker { get; set; } = new();
    public List<WorkspaceSeedOptions> Workspaces { get; set; } = [];

    /// <summary>
    /// Provides defense-in-depth trimming and case-insensitive deduplication (preserving first-seen order)
    /// across list properties. Replace semantics during <c>config.json</c> binding are enforced by
    /// <c>HaspraOptionsBinder</c>, while this method protects programmatic configuration, setup wizard loads,
    /// and post-configure paths.
    /// </summary>
    public void Normalize()
    {
        AllowedHosts = NormalizeDistinctStrings(AllowedHosts);
        AllowedOrigins = NormalizeDistinctStrings(AllowedOrigins);
        AllowedAdminHosts = NormalizeDistinctStrings(AllowedAdminHosts);

        OAuth ??= new OAuthOptions();
        OAuth.AllowedRedirectUriPatterns = NormalizeDistinctStrings(OAuth.AllowedRedirectUriPatterns);

        Workspaces ??= [];
        foreach (var ws in Workspaces)
        {
            if (ws is null) continue;
            ws.ProtectedBranches = NormalizeDistinctStrings(ws.ProtectedBranches);
        }
    }

    public static List<string> NormalizeDistinctStrings(IEnumerable<string>? values)
    {
        if (values is null) return [];

        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in values)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var trimmed = raw.Trim();
            if (seen.Add(trimmed))
            {
                result.Add(trimmed);
            }
        }

        return result;
    }
}

public sealed class OAuthOptions
{
    public int AccessTokenTtlHours { get; set; } = 24;
    public int RefreshTokenTtlDays { get; set; } = 30;
    public int AuthorizeTimeoutSeconds { get; set; } = 120;
    public int MaxPendingOAuthApprovals { get; set; } = 3;
    public List<string> AllowedRedirectUriPatterns { get; set; } =
    [
        "https://*.google.com/*",
        "https://*.googleusercontent.com/*",
        "http://127.0.0.1:*/*",
        "http://localhost:*/*"
    ];
}

public sealed class RunChecksOptions
{
    public int DefaultTimeoutSeconds { get; set; } = 120;
    public int MaxTimeoutSeconds { get; set; } = 600;
    public int MaxConcurrentProcesses { get; set; } = 3;
    public long MaxCapturedOutputBytes { get; set; } = 2 * 1024 * 1024;
    public int SseTailLines { get; set; } = 50;
}

public sealed class SpillCacheOptions
{
    public int MaxInlineBytes { get; set; } = 8800;
    public long MaxFileBytes { get; set; } = 2 * 1024 * 1024;
    public int MaxFiles { get; set; } = 20;
}

public sealed class LoopBreakerOptions
{
    public int MaxMutationsPerMinute { get; set; } = 10;
    public int MaxConsecutiveFailures { get; set; } = 3;
}

public sealed class WorkspaceSeedOptions
{
    public static readonly IReadOnlyList<string> DefaultProtectedBranches = ["main", "master", "production"];

    public string Alias { get; set; } = string.Empty;
    public string RootPath { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;
    public string Policy { get; set; } = "AskApprove";
    public string AutoApproveOverride { get; set; } = "FollowGlobal";
    public List<string> ProtectedBranches { get; set; } = [.. DefaultProtectedBranches];
}

public sealed partial class HaspraOptionsValidator : IValidateOptions<HaspraOptions>
{
    [GeneratedRegex("^[a-z0-9][a-z0-9-]{1,31}$", RegexOptions.Compiled)]
    private static partial Regex AliasRegex();

    public ValidateOptionsResult Validate(string? name, HaspraOptions options)
    {
        var failures = new List<string>();

        if (options.McpPort is < 1 or > 65535)
            failures.Add("McpPort must be between 1 and 65535.");

        if (options.AdminPort is < 1 or > 65535)
            failures.Add("AdminPort must be between 1 and 65535.");

        if (options.McpPort == options.AdminPort)
            failures.Add("McpPort and AdminPort must be distinct.");

        if (string.IsNullOrWhiteSpace(options.PublicMcpUrl) ||
            !Uri.TryCreate(options.PublicMcpUrl, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            failures.Add("PublicMcpUrl must be a valid absolute http/https URI.");

        if (options.AllowedAdminHosts is null || options.AllowedAdminHosts.Count == 0 ||
            options.AllowedAdminHosts.All(string.IsNullOrWhiteSpace))
            failures.Add("AllowedAdminHosts must contain at least one loopback host:port entry.");

        if (options.ApprovalTimeoutSeconds is < 5 or > 600)
            failures.Add("ApprovalTimeoutSeconds must be between 5 and 600.");

        if (options.MaxPendingApprovals is < 1 or > 200)
            failures.Add("MaxPendingApprovals must be between 1 and 200.");

        if (options.SessionRuleTtlMinutes is < 5 or > 1440)
            failures.Add("SessionRuleTtlMinutes must be between 5 and 1440.");

        if (options.AutoApproveFullTtlMinutes != 0 && options.AutoApproveFullTtlMinutes is < 5 or > 240)
            failures.Add("AutoApproveFullTtlMinutes must be 0 (disabled) or between 5 and 240.");

        if (options.MaxRequestBodyBytes is < 1024 or > 50 * 1024 * 1024)
            failures.Add("MaxRequestBodyBytes must be between 1 KiB and 50 MiB.");

        if (options.SpillCache.MaxInlineBytes is < 512 or > 65536)
            failures.Add("SpillCache.MaxInlineBytes must be between 512 and 65536.");

        if (options.SpillCache.MaxFileBytes is < 1024 or > 50 * 1024 * 1024)
            failures.Add("SpillCache.MaxFileBytes must be between 1 KiB and 50 MiB.");

        if (options.SpillCache.MaxFiles is < 1 or > 500)
            failures.Add("SpillCache.MaxFiles must be between 1 and 500.");

        if (options.OAuth.AccessTokenTtlHours is < 1 or > 720)
            failures.Add("OAuth.AccessTokenTtlHours must be between 1 and 720.");

        if (options.OAuth.RefreshTokenTtlDays is < 1 or > 365)
            failures.Add("OAuth.RefreshTokenTtlDays must be between 1 and 365.");

        if (options.OAuth.AuthorizeTimeoutSeconds is < 10 or > 600)
            failures.Add("OAuth.AuthorizeTimeoutSeconds must be between 10 and 600.");

        if (options.OAuth.MaxPendingOAuthApprovals is < 1 or > 50)
            failures.Add("OAuth.MaxPendingOAuthApprovals must be between 1 and 50.");

        if (options.RunChecks.DefaultTimeoutSeconds is < 5 or > 600)
            failures.Add("RunChecks.DefaultTimeoutSeconds must be between 5 and 600.");

        if (options.RunChecks.MaxTimeoutSeconds < options.RunChecks.DefaultTimeoutSeconds ||
            options.RunChecks.MaxTimeoutSeconds > 3600)
            failures.Add("RunChecks.MaxTimeoutSeconds must be >= RunChecks.DefaultTimeoutSeconds and <= 3600.");

        if (options.RunChecks.MaxConcurrentProcesses is < 1 or > 20)
            failures.Add("RunChecks.MaxConcurrentProcesses must be between 1 and 20.");

        if (options.RunChecks.MaxCapturedOutputBytes < 1024)
            failures.Add("RunChecks.MaxCapturedOutputBytes must be >= 1024.");

        if (options.RunChecks.SseTailLines is < 1 or > 1000)
            failures.Add("RunChecks.SseTailLines must be between 1 and 1000.");

        if (options.LoopBreaker.MaxMutationsPerMinute is < 1 or > 1000)
            failures.Add("LoopBreaker.MaxMutationsPerMinute must be between 1 and 1000.");

        if (options.LoopBreaker.MaxConsecutiveFailures is < 1 or > 100)
            failures.Add("LoopBreaker.MaxConsecutiveFailures must be between 1 and 100.");

        var aliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var ws in options.Workspaces)
        {
            if (string.IsNullOrWhiteSpace(ws.Alias) || !AliasRegex().IsMatch(ws.Alias))
                failures.Add($"Workspace alias '{ws.Alias}' must match ^[a-z0-9][a-z0-9-]{{1,31}}$.");
            else if (!aliases.Add(ws.Alias))
                failures.Add($"Duplicate workspace alias '{ws.Alias}'.");

            if (string.IsNullOrWhiteSpace(ws.RootPath))
                failures.Add($"Workspace '{ws.Alias}' must define RootPath.");

            if (ws.Policy is not ("AskApprove" or "ReadOnly"))
                failures.Add($"Workspace '{ws.Alias}' has invalid Policy '{ws.Policy}'.");

            if (ws.AutoApproveOverride is not ("FollowGlobal" or "AlwaysAsk" or "Safe"))
                failures.Add($"Workspace '{ws.Alias}' has invalid AutoApproveOverride '{ws.AutoApproveOverride}'.");
        }

        return failures.Count > 0
            ? ValidateOptionsResult.Fail(failures)
            : ValidateOptionsResult.Success;
    }
}
