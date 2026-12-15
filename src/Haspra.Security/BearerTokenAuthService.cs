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
}

public sealed class BearerTokenAuthService(
    IHaspraPathProvider pathProvider,
    ISecretProtector secretProtector,
    IOptions<HaspraOptions> options,
    ILogger<BearerTokenAuthService> logger) : IBearerTokenAuthService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly SemaphoreSlim _ioLock = new(1, 1);
    private readonly object _cacheSync = new();
    private SecretsDocument? _cached;
    private DateTime _cachedLastWriteUtc;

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

        await ForceReloadAsync(ct).ConfigureAwait(false);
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

    public async Task ReloadIfChangedAsync(CancellationToken ct = default)
    {
        if (!File.Exists(pathProvider.SecretsFilePath)) return;

        var lastWrite = File.GetLastWriteTimeUtc(pathProvider.SecretsFilePath);
        lock (_cacheSync)
        {
            if (_cached is not null && lastWrite == _cachedLastWriteUtc) return;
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
                await LoadFromDiskLockedAsync(ct).ConfigureAwait(false);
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
            if (_cached is null) await LoadFromDiskLockedAsync(ct).ConfigureAwait(false);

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
            if (_cached is null) await LoadFromDiskLockedAsync(ct).ConfigureAwait(false);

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

    private async Task ForceReloadAsync(CancellationToken ct)
    {
        if (!File.Exists(pathProvider.SecretsFilePath)) return;
        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try { await LoadFromDiskLockedAsync(ct).ConfigureAwait(false); }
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
