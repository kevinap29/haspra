using System.ComponentModel;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Haspra.Core.Common;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Haspra.Security;

public sealed class SecretsCorruptException(string message, Exception? inner = null) : Exception(message, inner);

public sealed class SecretsDocument
{
    public string ActiveTokenHash { get; set; } = string.Empty;
    public string ActiveTokenFingerprint { get; set; } = string.Empty;
    public DateTime CreatedUtc { get; set; }
    public DateTime? LastUsedUtc { get; set; }
    public string? PreviousTokenHash { get; set; }
    public string? PreviousTokenFingerprint { get; set; }
    public DateTime? PreviousTokenExpiresUtc { get; set; }

    public string OAuthClientId { get; set; } = string.Empty;
    public string ActiveClientSecretHash { get; set; } = string.Empty;
    public string ActiveClientSecretFingerprint { get; set; } = string.Empty;
    public DateTime ClientSecretCreatedUtc { get; set; }
    public DateTime? LastOAuthUsedUtc { get; set; }
    public string? PreviousClientSecretHash { get; set; }
    public string? PreviousClientSecretFingerprint { get; set; }
    public DateTime? PreviousClientSecretExpiresUtc { get; set; }
    public List<OAuthSessionRecord> OAuthSessions { get; set; } = [];
}

public sealed class OAuthSessionRecord
{
    public string SessionId { get; set; } = string.Empty;
    public string AccessTokenHash { get; set; } = string.Empty;
    public string AccessTokenFingerprint { get; set; } = string.Empty;
    public DateTime AccessTokenExpiresUtc { get; set; }
    public string RefreshTokenHash { get; set; } = string.Empty;
    public DateTime RefreshTokenExpiresUtc { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime? LastUsedUtc { get; set; }
    public string RedirectHost { get; set; } = string.Empty;
    public List<string> RotatedRefreshTokenHashes { get; set; } = [];
}

public sealed class BearerTokenAuthService(
    IHaspraPathProvider pathProvider,
    ISecretProtector secretProtector,
    IOptions<HaspraOptions> options,
    ILogger<BearerTokenAuthService> logger) : IBearerTokenAuthService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly TimeSpan MissForceReloadCooldown = TimeSpan.FromSeconds(2);
    private readonly SemaphoreSlim _ioLock = new(1, 1);
    private readonly object _cacheSync = new();
    private SecretsDocument? _cached;
    private DateTime _cachedLastWriteUtc;
    private DateTime _lastMissForceReloadUtc = DateTime.MinValue;
    private long _diskReloadCount;

    [EditorBrowsable(EditorBrowsableState.Never)]
    public long DiskReloadCount => Interlocked.Read(ref _diskReloadCount);

    public async Task<SecretBootstrapResult> EnsureInitializedAsync(CancellationToken ct = default)
    {
        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            pathProvider.EnsureDirectoriesExist();
            if (File.Exists(pathProvider.SecretsFilePath))
            {
                await LoadFromDiskLockedAsync(ct).ConfigureAwait(false);
                string clientId;
                lock (_cacheSync)
                {
                    clientId = _cached!.OAuthClientId;
                }
                return new SecretBootstrapResult(false, clientId, null, null);
            }

            var now = DateTime.UtcNow;
            var pat = GenerateToken("haspra_live_", 32);
            var clientIdNew = GenerateToken("haspra_client_", 16);
            var clientSecret = GenerateToken("haspra_secret_", 32);

            var doc = new SecretsDocument
            {
                ActiveTokenHash = ComputeSha256Hex(pat),
                ActiveTokenFingerprint = ComputeFingerprint(pat),
                CreatedUtc = now,
                OAuthClientId = clientIdNew,
                ActiveClientSecretHash = ComputeSha256Hex(clientSecret),
                ActiveClientSecretFingerprint = ComputeFingerprint(clientSecret),
                ClientSecretCreatedUtc = now,
                OAuthSessions = []
            };

            await SaveToDiskLockedAsync(doc, ct).ConfigureAwait(false);
            logger.LogInformation("Bootstrapped new Haspra secrets store at {Path}", pathProvider.SecretsFilePath);

            return new SecretBootstrapResult(true, clientIdNew, clientSecret, pat);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task<TokenAuthResult> ValidateBearerTokenAsync(string rawToken, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(rawToken))
            return new TokenAuthResult(false, HaspraTokenKind.None, null, "Missing bearer token.");

        var token = rawToken.Trim();
        var isOAuth = token.StartsWith("haspra_at_", StringComparison.Ordinal);
        var isPat = token.StartsWith("haspra_live_", StringComparison.Ordinal);
        if (!isOAuth && !isPat)
            return new TokenAuthResult(false, HaspraTokenKind.None, null, "Unsupported token prefix.");

        await ReloadIfChangedAsync(ct).ConfigureAwait(false);

        var candidateHashBytes = ComputeSha256Bytes(token);
        var match = MatchTokenInCache(candidateHashBytes, isOAuth);
        if (match.IsAuthenticated) return match;

        await TryReloadOnMissAsync(ct).ConfigureAwait(false);
        return MatchTokenInCache(candidateHashBytes, isOAuth);
    }

    public async Task<TokenStatusDto> GetStatusAsync(CancellationToken ct = default)
    {
        await ReloadIfChangedAsync(ct).ConfigureAwait(false);
        lock (_cacheSync)
        {
            var doc = _cached ?? throw new InvalidOperationException("Secrets store has not been initialized.");
            var now = DateTime.UtcNow;
            var activeSessions = doc.OAuthSessions.Count(s => s.AccessTokenExpiresUtc > now || s.RefreshTokenExpiresUtc > now);

            return new TokenStatusDto(
                ActiveFingerprint: doc.ActiveTokenFingerprint,
                CreatedUtc: doc.CreatedUtc,
                LastUsedUtc: doc.LastUsedUtc,
                StorageKind: secretProtector.StorageKind,
                PreviousFingerprint: doc.PreviousTokenExpiresUtc > now ? doc.PreviousTokenFingerprint : null,
                PreviousExpiresUtc: doc.PreviousTokenExpiresUtc > now ? doc.PreviousTokenExpiresUtc : null,
                OAuth: new OAuthTokenStatusDto(
                    ClientId: doc.OAuthClientId,
                    ClientSecretFingerprint: doc.ActiveClientSecretFingerprint,
                    ClientSecretCreatedUtc: doc.ClientSecretCreatedUtc,
                    LastOAuthUsedUtc: doc.LastOAuthUsedUtc,
                    ActiveSessionsCount: activeSessions,
                    AccessTokenTtlHours: options.Value.OAuth.AccessTokenTtlHours,
                    RefreshTokenTtlDays: options.Value.OAuth.RefreshTokenTtlDays,
                    PreviousClientSecretFingerprint: doc.PreviousClientSecretExpiresUtc > now ? doc.PreviousClientSecretFingerprint : null,
                    PreviousClientSecretExpiresUtc: doc.PreviousClientSecretExpiresUtc > now ? doc.PreviousClientSecretExpiresUtc : null));
        }
    }

    public Task ReloadIfChangedAsync(CancellationToken ct = default) =>
        ReloadIfChangedAndCheckUpdatedAsync(ct);

    public async Task<bool> ReloadIfChangedAndCheckUpdatedAsync(CancellationToken ct = default)
    {
        if (!File.Exists(pathProvider.SecretsFilePath)) return false;

        var lastWrite = File.GetLastWriteTimeUtc(pathProvider.SecretsFilePath);
        lock (_cacheSync)
        {
            if (_cached is not null && lastWrite == _cachedLastWriteUtc) return false;
        }

        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            lastWrite = File.GetLastWriteTimeUtc(pathProvider.SecretsFilePath);
            bool needsLoad;
            lock (_cacheSync)
            {
                needsLoad = _cached is null || lastWrite != _cachedLastWriteUtc;
            }
            if (needsLoad)
            {
                await LoadFromDiskLockedAsync(ct).ConfigureAwait(false);
                return true;
            }
            return false;
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task<StaticTokenRotationResult> RotateStaticTokenAsync(string mode, CancellationToken ct = default)
    {
        var normalizedMode = NormalizeRotationMode(mode);
        var keepPrevious = normalizedMode == "grace_10m";

        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            pathProvider.EnsureDirectoriesExist();
            var now = DateTime.UtcNow;
            var newPat = GenerateToken("haspra_live_", 32);
            SecretsDocument doc;

            if (File.Exists(pathProvider.SecretsFilePath))
            {
                try
                {
                    await LoadFromDiskLockedAsync(ct).ConfigureAwait(false);
                    lock (_cacheSync) { doc = _cached!; }
                }
                catch (SecretsCorruptException) when (!keepPrevious)
                {
                    // Explicit recovery path documented in spec: 'haspra token rotate --mode revoke_now'
                    var clientIdNew = GenerateToken("haspra_client_", 16);
                    var clientSecretNew = GenerateToken("haspra_secret_", 32);
                    doc = new SecretsDocument
                    {
                        OAuthClientId = clientIdNew,
                        ActiveClientSecretHash = ComputeSha256Hex(clientSecretNew),
                        ActiveClientSecretFingerprint = ComputeFingerprint(clientSecretNew),
                        ClientSecretCreatedUtc = now,
                        OAuthSessions = []
                    };
                }
            }
            else
            {
                var clientIdNew = GenerateToken("haspra_client_", 16);
                var clientSecretNew = GenerateToken("haspra_secret_", 32);
                doc = new SecretsDocument
                {
                    OAuthClientId = clientIdNew,
                    ActiveClientSecretHash = ComputeSha256Hex(clientSecretNew),
                    ActiveClientSecretFingerprint = ComputeFingerprint(clientSecretNew),
                    ClientSecretCreatedUtc = now,
                    OAuthSessions = []
                };
            }

            lock (_cacheSync)
            {
                if (keepPrevious && !string.IsNullOrWhiteSpace(doc.ActiveTokenHash))
                {
                    doc.PreviousTokenHash = doc.ActiveTokenHash;
                    doc.PreviousTokenFingerprint = doc.ActiveTokenFingerprint;
                    doc.PreviousTokenExpiresUtc = now.AddMinutes(10);
                }
                else
                {
                    doc.PreviousTokenHash = null;
                    doc.PreviousTokenFingerprint = null;
                    doc.PreviousTokenExpiresUtc = null;
                }

                doc.ActiveTokenHash = ComputeSha256Hex(newPat);
                doc.ActiveTokenFingerprint = ComputeFingerprint(newPat);
                doc.CreatedUtc = now;
            }

            await SaveToDiskLockedAsync(doc, ct).ConfigureAwait(false);
            var status = BuildTokenStatusSnapshot();
            return new StaticTokenRotationResult(newPat, options.Value.PublicMcpUrl, status);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task<TokenStatusDto> RevokePreviousStaticTokenAsync(CancellationToken ct = default)
    {
        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await EnsureLatestLoadedLockedAsync(ct).ConfigureAwait(false);

            SecretsDocument snapshot;
            lock (_cacheSync)
            {
                var doc = _cached!;
                doc.PreviousTokenHash = null;
                doc.PreviousTokenFingerprint = null;
                doc.PreviousTokenExpiresUtc = null;
                snapshot = doc;
            }

            await SaveToDiskLockedAsync(snapshot, ct).ConfigureAwait(false);
            return BuildTokenStatusSnapshot();
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task<OAuthClientSecretRotationResult> RotateOAuthClientSecretAsync(string mode, CancellationToken ct = default)
    {
        var normalizedMode = NormalizeRotationMode(mode);
        var keepPrevious = normalizedMode == "grace_10m";

        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await EnsureLatestLoadedLockedAsync(ct).ConfigureAwait(false);

            var now = DateTime.UtcNow;
            var newSecret = GenerateToken("haspra_secret_", 32);
            SecretsDocument snapshot;
            string clientId;

            lock (_cacheSync)
            {
                var doc = _cached!;
                if (keepPrevious && !string.IsNullOrWhiteSpace(doc.ActiveClientSecretHash))
                {
                    doc.PreviousClientSecretHash = doc.ActiveClientSecretHash;
                    doc.PreviousClientSecretFingerprint = doc.ActiveClientSecretFingerprint;
                    doc.PreviousClientSecretExpiresUtc = now.AddMinutes(10);
                }
                else
                {
                    doc.PreviousClientSecretHash = null;
                    doc.PreviousClientSecretFingerprint = null;
                    doc.PreviousClientSecretExpiresUtc = null;
                }

                doc.ActiveClientSecretHash = ComputeSha256Hex(newSecret);
                doc.ActiveClientSecretFingerprint = ComputeFingerprint(newSecret);
                doc.ClientSecretCreatedUtc = now;
                clientId = doc.OAuthClientId;
                snapshot = doc;
            }

            await SaveToDiskLockedAsync(snapshot, ct).ConfigureAwait(false);
            var status = BuildTokenStatusSnapshot();
            return new OAuthClientSecretRotationResult(clientId, newSecret, options.Value.PublicMcpUrl, status);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task<TokenStatusDto> RevokePreviousOAuthClientSecretAsync(CancellationToken ct = default)
    {
        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await EnsureLatestLoadedLockedAsync(ct).ConfigureAwait(false);

            SecretsDocument snapshot;
            lock (_cacheSync)
            {
                var doc = _cached!;
                doc.PreviousClientSecretHash = null;
                doc.PreviousClientSecretFingerprint = null;
                doc.PreviousClientSecretExpiresUtc = null;
                snapshot = doc;
            }

            await SaveToDiskLockedAsync(snapshot, ct).ConfigureAwait(false);
            return BuildTokenStatusSnapshot();
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task<OAuthSessionsRevocationResult> RevokeAllOAuthSessionsAsync(CancellationToken ct = default)
    {
        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await EnsureLatestLoadedLockedAsync(ct).ConfigureAwait(false);

            int revokedCount;
            SecretsDocument snapshot;
            lock (_cacheSync)
            {
                var doc = _cached!;
                revokedCount = doc.OAuthSessions.Count;
                doc.OAuthSessions = [];
                snapshot = doc;
            }

            await SaveToDiskLockedAsync(snapshot, ct).ConfigureAwait(false);
            return new OAuthSessionsRevocationResult(revokedCount, BuildTokenStatusSnapshot());
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task<OAuthClientValidationResult> ValidateOAuthClientAsync(
        string clientId,
        string? clientSecret,
        bool requireSecret,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(clientId))
            return new OAuthClientValidationResult(false, "Missing client_id.");

        if (requireSecret && string.IsNullOrWhiteSpace(clientSecret))
            return new OAuthClientValidationResult(false, "Missing client_secret.");

        await ReloadIfChangedAsync(ct).ConfigureAwait(false);
        var check = MatchOAuthClientInCache(clientId.Trim(), clientSecret?.Trim(), requireSecret);
        if (check.IsValid) return check;

        await TryReloadOnMissAsync(ct).ConfigureAwait(false);
        return MatchOAuthClientInCache(clientId.Trim(), clientSecret?.Trim(), requireSecret);
    }

    public async Task<OAuthSessionIssuanceResult> IssueOAuthSessionAsync(string redirectHost, CancellationToken ct = default)
    {
        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await EnsureLatestLoadedLockedAsync(ct).ConfigureAwait(false);

            var now = DateTime.UtcNow;
            var accessToken = GenerateToken("haspra_at_", 32);
            var refreshToken = GenerateToken("haspra_rt_", 32);
            var accessTtlHours = options.Value.OAuth.AccessTokenTtlHours;
            var refreshTtlDays = options.Value.OAuth.RefreshTokenTtlDays;
            var sessionId = Guid.NewGuid().ToString("N");

            SecretsDocument snapshot;
            lock (_cacheSync)
            {
                var doc = _cached!;
                var pruned = doc.OAuthSessions
                    .Where(s => s.RefreshTokenExpiresUtc > now)
                    .ToList();

                pruned.Add(new OAuthSessionRecord
                {
                    SessionId = sessionId,
                    AccessTokenHash = ComputeSha256Hex(accessToken),
                    AccessTokenFingerprint = ComputeFingerprint(accessToken),
                    AccessTokenExpiresUtc = now.AddHours(accessTtlHours),
                    RefreshTokenHash = ComputeSha256Hex(refreshToken),
                    RefreshTokenExpiresUtc = now.AddDays(refreshTtlDays),
                    CreatedUtc = now,
                    LastUsedUtc = now,
                    RedirectHost = redirectHost,
                    RotatedRefreshTokenHashes = []
                });

                doc.OAuthSessions = pruned;
                doc.LastOAuthUsedUtc = now;
                snapshot = doc;
            }

            await SaveToDiskLockedAsync(snapshot, ct).ConfigureAwait(false);
            return new OAuthSessionIssuanceResult(
                SessionId: sessionId,
                AccessToken: accessToken,
                RefreshToken: refreshToken,
                ExpiresInSeconds: accessTtlHours * 3600,
                TokenStatus: BuildTokenStatusSnapshot());
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task<OAuthRefreshResult> RefreshOAuthSessionAsync(string rawRefreshToken, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(rawRefreshToken) ||
            !rawRefreshToken.Trim().StartsWith("haspra_rt_", StringComparison.Ordinal))
        {
            return new OAuthRefreshResult(false, false, "invalid_grant", "Invalid refresh token.");
        }

        var token = rawRefreshToken.Trim();
        var candidateBytes = ComputeSha256Bytes(token);

        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await EnsureLatestLoadedLockedAsync(ct).ConfigureAwait(false);

            var now = DateTime.UtcNow;
            var accessTtlHours = options.Value.OAuth.AccessTokenTtlHours;
            var refreshTtlDays = options.Value.OAuth.RefreshTokenTtlDays;

            bool replayDetected = false;
            bool dirty = false;
            OAuthSessionIssuanceResult? issuance = null;
            string? errCode = null;
            string? errDesc = null;
            SecretsDocument snapshot;

            lock (_cacheSync)
            {
                var doc = _cached!;
                snapshot = doc;

                // 1. Replay detection: check if candidate matches ANY previously-rotated refresh token
                OAuthSessionRecord? replayedSession = null;
                foreach (var session in doc.OAuthSessions)
                {
                    if (session.RotatedRefreshTokenHashes is not null &&
                        session.RotatedRefreshTokenHashes.Any(h => HexHashEquals(candidateBytes, h)))
                    {
                        replayedSession = session;
                        break;
                    }
                }

                if (replayedSession is not null)
                {
                    doc.OAuthSessions = doc.OAuthSessions
                        .Where(s => s.SessionId != replayedSession.SessionId)
                        .ToList();
                    replayDetected = true;
                    dirty = true;
                    errCode = "invalid_grant";
                    errDesc = "Refresh token replay detected; OAuth session revoked.";
                }
                else
                {
                    // 2. Active refresh token lookup
                    var activeSession = doc.OAuthSessions.FirstOrDefault(s =>
                        HexHashEquals(candidateBytes, s.RefreshTokenHash));

                    if (activeSession is null)
                    {
                        errCode = "invalid_grant";
                        errDesc = "Invalid or unknown refresh token.";
                    }
                    else if (activeSession.RefreshTokenExpiresUtc <= now)
                    {
                        doc.OAuthSessions = doc.OAuthSessions
                            .Where(s => s.SessionId != activeSession.SessionId)
                            .ToList();
                        dirty = true;
                        errCode = "invalid_grant";
                        errDesc = "Refresh token has expired.";
                    }
                    else
                    {
                        // Rotate BOTH access_token (24h) and refresh_token (30d) atomically
                        var newAccess = GenerateToken("haspra_at_", 32);
                        var newRefresh = GenerateToken("haspra_rt_", 32);

                        activeSession.RotatedRefreshTokenHashes ??= [];
                        activeSession.RotatedRefreshTokenHashes.Add(activeSession.RefreshTokenHash);
                        if (activeSession.RotatedRefreshTokenHashes.Count > 20)
                        {
                            activeSession.RotatedRefreshTokenHashes.RemoveRange(0, activeSession.RotatedRefreshTokenHashes.Count - 20);
                        }

                        activeSession.AccessTokenHash = ComputeSha256Hex(newAccess);
                        activeSession.AccessTokenFingerprint = ComputeFingerprint(newAccess);
                        activeSession.AccessTokenExpiresUtc = now.AddHours(accessTtlHours);
                        activeSession.RefreshTokenHash = ComputeSha256Hex(newRefresh);
                        activeSession.RefreshTokenExpiresUtc = now.AddDays(refreshTtlDays);
                        activeSession.LastUsedUtc = now;
                        doc.LastOAuthUsedUtc = now;
                        dirty = true;

                        issuance = new OAuthSessionIssuanceResult(
                            SessionId: activeSession.SessionId,
                            AccessToken: newAccess,
                            RefreshToken: newRefresh,
                            ExpiresInSeconds: accessTtlHours * 3600,
                            TokenStatus: BuildTokenStatusLocked(doc));
                    }
                }
            }

            if (dirty)
            {
                await SaveToDiskLockedAsync(snapshot, ct).ConfigureAwait(false);
            }

            if (issuance is not null)
            {
                return new OAuthRefreshResult(true, false, null, null, issuance, issuance.TokenStatus);
            }

            return new OAuthRefreshResult(
                false,
                replayDetected,
                errCode ?? "invalid_grant",
                errDesc ?? "Refresh failed.",
                null,
                dirty ? BuildTokenStatusSnapshot() : null);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task<bool> RevokeOAuthTokenAsync(string rawToken, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(rawToken)) return false;

        var candidateBytes = ComputeSha256Bytes(rawToken.Trim());
        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await EnsureLatestLoadedLockedAsync(ct).ConfigureAwait(false);

            bool removed;
            SecretsDocument snapshot;
            lock (_cacheSync)
            {
                var doc = _cached!;
                var before = doc.OAuthSessions.Count;
                doc.OAuthSessions = doc.OAuthSessions
                    .Where(s =>
                        !HexHashEquals(candidateBytes, s.AccessTokenHash) &&
                        !HexHashEquals(candidateBytes, s.RefreshTokenHash) &&
                        !(s.RotatedRefreshTokenHashes?.Any(h => HexHashEquals(candidateBytes, h)) ?? false))
                    .ToList();
                removed = doc.OAuthSessions.Count != before;
                snapshot = doc;
            }

            if (removed)
            {
                await SaveToDiskLockedAsync(snapshot, ct).ConfigureAwait(false);
            }

            return removed;
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task AddOAuthSessionForTestingOrFlowAsync(
        string plaintextAccessToken,
        string plaintextRefreshToken,
        string redirectHost,
        CancellationToken ct = default)
    {
        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await EnsureLatestLoadedLockedAsync(ct).ConfigureAwait(false);

            SecretsDocument snapshot;
            var now = DateTime.UtcNow;
            lock (_cacheSync)
            {
                var updatedSessions = new List<OAuthSessionRecord>(_cached!.OAuthSessions)
                {
                    new()
                    {
                        SessionId = Guid.NewGuid().ToString("N"),
                        AccessTokenHash = ComputeSha256Hex(plaintextAccessToken),
                        AccessTokenFingerprint = ComputeFingerprint(plaintextAccessToken),
                        AccessTokenExpiresUtc = now.AddHours(options.Value.OAuth.AccessTokenTtlHours),
                        RefreshTokenHash = ComputeSha256Hex(plaintextRefreshToken),
                        RefreshTokenExpiresUtc = now.AddDays(options.Value.OAuth.RefreshTokenTtlDays),
                        CreatedUtc = now,
                        RedirectHost = redirectHost
                    }
                };
                _cached.OAuthSessions = updatedSessions;
                snapshot = _cached;
            }

            await SaveToDiskLockedAsync(snapshot, ct).ConfigureAwait(false);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task RotateStaticTokenForTestingAsync(
        string newPlaintextPat,
        bool keepPreviousWithGrace,
        TimeSpan? gracePeriod = null,
        CancellationToken ct = default)
    {
        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await EnsureLatestLoadedLockedAsync(ct).ConfigureAwait(false);

            SecretsDocument snapshot;
            var now = DateTime.UtcNow;
            lock (_cacheSync)
            {
                var doc = _cached!;
                if (keepPreviousWithGrace)
                {
                    doc.PreviousTokenHash = doc.ActiveTokenHash;
                    doc.PreviousTokenFingerprint = doc.ActiveTokenFingerprint;
                    doc.PreviousTokenExpiresUtc = now.Add(gracePeriod ?? TimeSpan.FromMinutes(10));
                }
                else
                {
                    doc.PreviousTokenHash = null;
                    doc.PreviousTokenFingerprint = null;
                    doc.PreviousTokenExpiresUtc = null;
                }

                doc.ActiveTokenHash = ComputeSha256Hex(newPlaintextPat);
                doc.ActiveTokenFingerprint = ComputeFingerprint(newPlaintextPat);
                doc.CreatedUtc = now;
                snapshot = doc;
            }

            await SaveToDiskLockedAsync(snapshot, ct).ConfigureAwait(false);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    private OAuthClientValidationResult MatchOAuthClientInCache(string clientId, string? clientSecret, bool requireSecret)
    {
        lock (_cacheSync)
        {
            var doc = _cached;
            if (doc is null)
                return new OAuthClientValidationResult(false, "Secrets store not initialized.");

            if (!Utf8FixedTimeEquals(clientId, doc.OAuthClientId))
                return new OAuthClientValidationResult(false, "Invalid client_id.");

            if (!requireSecret)
                return new OAuthClientValidationResult(true);

            var secretBytes = ComputeSha256Bytes(clientSecret!);
            if (HexHashEquals(secretBytes, doc.ActiveClientSecretHash))
                return new OAuthClientValidationResult(true);

            var now = DateTime.UtcNow;
            if (!string.IsNullOrWhiteSpace(doc.PreviousClientSecretHash) &&
                doc.PreviousClientSecretExpiresUtc.HasValue &&
                doc.PreviousClientSecretExpiresUtc.Value > now &&
                HexHashEquals(secretBytes, doc.PreviousClientSecretHash))
            {
                return new OAuthClientValidationResult(true);
            }

            return new OAuthClientValidationResult(false, "Invalid client_secret.");
        }
    }

    private TokenStatusDto BuildTokenStatusSnapshot()
    {
        lock (_cacheSync)
        {
            var doc = _cached ?? throw new InvalidOperationException("Secrets store has not been initialized.");
            return BuildTokenStatusLocked(doc);
        }
    }

    private TokenStatusDto BuildTokenStatusLocked(SecretsDocument doc)
    {
        var now = DateTime.UtcNow;
        var activeSessions = doc.OAuthSessions.Count(s => s.AccessTokenExpiresUtc > now || s.RefreshTokenExpiresUtc > now);

        return new TokenStatusDto(
            ActiveFingerprint: doc.ActiveTokenFingerprint,
            CreatedUtc: doc.CreatedUtc,
            LastUsedUtc: doc.LastUsedUtc,
            StorageKind: secretProtector.StorageKind,
            PreviousFingerprint: doc.PreviousTokenExpiresUtc > now ? doc.PreviousTokenFingerprint : null,
            PreviousExpiresUtc: doc.PreviousTokenExpiresUtc > now ? doc.PreviousTokenExpiresUtc : null,
            OAuth: new OAuthTokenStatusDto(
                ClientId: doc.OAuthClientId,
                ClientSecretFingerprint: doc.ActiveClientSecretFingerprint,
                ClientSecretCreatedUtc: doc.ClientSecretCreatedUtc,
                LastOAuthUsedUtc: doc.LastOAuthUsedUtc,
                ActiveSessionsCount: activeSessions,
                AccessTokenTtlHours: options.Value.OAuth.AccessTokenTtlHours,
                RefreshTokenTtlDays: options.Value.OAuth.RefreshTokenTtlDays,
                PreviousClientSecretFingerprint: doc.PreviousClientSecretExpiresUtc > now ? doc.PreviousClientSecretFingerprint : null,
                PreviousClientSecretExpiresUtc: doc.PreviousClientSecretExpiresUtc > now ? doc.PreviousClientSecretExpiresUtc : null));
    }

    private static string NormalizeRotationMode(string mode)
    {
        var norm = (mode ?? string.Empty).Trim().ToLowerInvariant();
        if (norm is not ("grace_10m" or "revoke_now"))
            throw new ArgumentException($"Unsupported rotation mode '{mode}'. Allowed: grace_10m, revoke_now.", nameof(mode));
        return norm;
    }

    private static bool Utf8FixedTimeEquals(string left, string right)
    {
        var leftBytes = Encoding.UTF8.GetBytes(left);
        var rightBytes = Encoding.UTF8.GetBytes(right);
        return leftBytes.Length == rightBytes.Length &&
               CryptographicOperations.FixedTimeEquals(leftBytes, rightBytes);
    }

    private async Task TryReloadOnMissAsync(CancellationToken ct)
    {
        if (!File.Exists(pathProvider.SecretsFilePath)) return;

        var lastWrite = File.GetLastWriteTimeUtc(pathProvider.SecretsFilePath);
        var now = DateTime.UtcNow;
        var shouldReload = false;
        lock (_cacheSync)
        {
            if (_cached is null || lastWrite != _cachedLastWriteUtc)
            {
                shouldReload = true;
            }
            else if ((now - _lastMissForceReloadUtc) >= MissForceReloadCooldown)
            {
                _lastMissForceReloadUtc = now;
                shouldReload = true;
            }
        }

        if (!shouldReload) return;

        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await LoadFromDiskLockedAsync(ct).ConfigureAwait(false);
            lock (_cacheSync)
            {
                _lastMissForceReloadUtc = DateTime.UtcNow;
            }
        }
        finally { _ioLock.Release(); }
    }

    private TokenAuthResult MatchTokenInCache(byte[] candidateHashBytes, bool isOAuth)
    {
        lock (_cacheSync)
        {
            var doc = _cached;
            if (doc is null) return new TokenAuthResult(false, HaspraTokenKind.None, null, "Secrets store not initialized.");

            var now = DateTime.UtcNow;
            if (!isOAuth)
            {
                if (HexHashEquals(candidateHashBytes, doc.ActiveTokenHash))
                {
                    doc.LastUsedUtc = now;
                    return new TokenAuthResult(true, HaspraTokenKind.StaticPat, doc.ActiveTokenFingerprint);
                }

                if (!string.IsNullOrWhiteSpace(doc.PreviousTokenHash) &&
                    doc.PreviousTokenExpiresUtc.HasValue &&
                    doc.PreviousTokenExpiresUtc.Value > now &&
                    HexHashEquals(candidateHashBytes, doc.PreviousTokenHash))
                {
                    doc.LastUsedUtc = now;
                    return new TokenAuthResult(true, HaspraTokenKind.StaticPat, doc.PreviousTokenFingerprint);
                }

                return new TokenAuthResult(false, HaspraTokenKind.None, null, "Invalid static bearer token.");
            }

            foreach (var session in doc.OAuthSessions)
            {
                if (session.AccessTokenExpiresUtc > now && HexHashEquals(candidateHashBytes, session.AccessTokenHash))
                {
                    session.LastUsedUtc = now;
                    doc.LastOAuthUsedUtc = now;
                    return new TokenAuthResult(true, HaspraTokenKind.OAuthAccessToken, session.AccessTokenFingerprint);
                }
            }

            return new TokenAuthResult(false, HaspraTokenKind.None, null, "Invalid or expired OAuth access token.");
        }
    }

    private async Task EnsureLatestLoadedLockedAsync(CancellationToken ct)
    {
        if (!File.Exists(pathProvider.SecretsFilePath))
        {
            return;
        }

        var lastWrite = File.GetLastWriteTimeUtc(pathProvider.SecretsFilePath);
        bool needsLoad;
        lock (_cacheSync)
        {
            needsLoad = _cached is null || lastWrite != _cachedLastWriteUtc;
        }

        if (needsLoad)
        {
            await LoadFromDiskLockedAsync(ct).ConfigureAwait(false);
        }
    }

    private async Task LoadFromDiskLockedAsync(CancellationToken ct)
    {
        try
        {
            var plaintext = await secretProtector.ReadProtectedFileAsync(pathProvider.SecretsFilePath, ct).ConfigureAwait(false);
            if (plaintext is null || plaintext.Length == 0)
                throw new SecretsCorruptException("secrets.dat is empty or unreadable. Run 'haspra token rotate --mode revoke_now' to recover.");

            var doc = JsonSerializer.Deserialize<SecretsDocument>(plaintext, JsonOptions);
            if (doc is null || string.IsNullOrWhiteSpace(doc.ActiveTokenHash) || string.IsNullOrWhiteSpace(doc.OAuthClientId))
                throw new SecretsCorruptException("secrets.dat has invalid schema. Run 'haspra token rotate --mode revoke_now' to recover.");

            var writeTime = File.GetLastWriteTimeUtc(pathProvider.SecretsFilePath);
            lock (_cacheSync)
            {
                _cached = doc;
                _cachedLastWriteUtc = writeTime;
            }

            Interlocked.Increment(ref _diskReloadCount);
        }
        catch (SecretsCorruptException) { throw; }
        catch (Exception ex)
        {
            throw new SecretsCorruptException(
                $"Failed to decrypt or parse secrets.dat ({ex.Message}). Run 'haspra token rotate --mode revoke_now' to recover.", ex);
        }
    }

    private async Task SaveToDiskLockedAsync(SecretsDocument doc, CancellationToken ct)
    {
        byte[] bytes;
        lock (_cacheSync)
        {
            bytes = JsonSerializer.SerializeToUtf8Bytes(doc, JsonOptions);
        }

        await secretProtector.WriteProtectedFileAsync(pathProvider.SecretsFilePath, bytes, ct).ConfigureAwait(false);
        var writeTime = File.GetLastWriteTimeUtc(pathProvider.SecretsFilePath);
        lock (_cacheSync)
        {
            _cached = doc;
            _cachedLastWriteUtc = writeTime;
        }
    }

    public static string GenerateToken(string prefix, int randomByteLength)
    {
        var bytes = RandomNumberGenerator.GetBytes(randomByteLength);
        var b64Url = Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return prefix + b64Url;
    }

    public static string ComputeSha256Hex(string raw) =>
        Convert.ToHexString(ComputeSha256Bytes(raw)).ToLowerInvariant();

    private static byte[] ComputeSha256Bytes(string raw) =>
        SHA256.HashData(Encoding.UTF8.GetBytes(raw));

    private static string ComputeFingerprint(string raw) => $"sha256:{ComputeSha256Hex(raw)[..12]}";

    private static bool HexHashEquals(byte[] candidateSha256Bytes, string expectedHex)
    {
        if (string.IsNullOrWhiteSpace(expectedHex) || expectedHex.Length != 64) return false;
        try
        {
            var expectedBytes = Convert.FromHexString(expectedHex);
            return CryptographicOperations.FixedTimeEquals(candidateSha256Bytes, expectedBytes);
        }
        catch { return false; }
    }
}
