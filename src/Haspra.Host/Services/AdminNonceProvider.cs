using System.Security.Cryptography;

namespace Haspra.Host.Services;

public sealed class AdminNonceProvider
{
    public string CsrfNonce { get; } = GenerateNonce();
    public string CspScriptNonce { get; } = GenerateNonce();

    private static string GenerateNonce() =>
        Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
}
