using System.Text.RegularExpressions;
using Haspra.Core.Common;

namespace Haspra.Security;

public sealed partial class OutputRedactor : IOutputRedactor
{
    private const string RedactedPlaceholder = "[REDACTED]";
    private const int MatchTimeoutMs = 2000;

    [GeneratedRegex(
        @"haspra_(?:live|at|rt|secret|code|poll)_[A-Za-z0-9_\-]+",
        RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: MatchTimeoutMs)]
    private static partial Regex HaspraTokenRegex();

    [GeneratedRegex(
        @"vlt_(?:live|at|rt|sec|code|sess|poll)_[A-Za-z0-9_\-]+",
        RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: MatchTimeoutMs)]
    private static partial Regex VaultraTokenRegex();

    [GeneratedRegex(
        @"mur_(?:live|at|rt|sec|code|sess|poll)_[A-Za-z0-9_\-]+",
        RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: MatchTimeoutMs)]
    private static partial Regex MuaraTokenRegex();

    [GeneratedRegex(
        @"(Authorization(?>\s*):(?>\s*)Bearer(?>\s+))[A-Za-z0-9._\-~+/=]+",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        matchTimeoutMilliseconds: MatchTimeoutMs)]
    private static partial Regex AuthBearerRegex();

    [GeneratedRegex(
        @"-----BEGIN [A-Z0-9 ]{0,40}PRIVATE KEY-----(?:(?!-----BEGIN )[\s\S]){0,65536}?-----END [A-Z0-9 ]{0,40}PRIVATE KEY-----",
        RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: MatchTimeoutMs)]
    private static partial Regex PrivateKeyBlockRegex();

    [GeneratedRegex(
        @"-----BEGIN [A-Z0-9 ]{0,40}PRIVATE KEY-----",
        RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: MatchTimeoutMs)]
    private static partial Regex PrivateKeyHeaderRegex();

    public string Redact(string input)
    {
        if (string.IsNullOrEmpty(input)) return input;

        try
        {
            var result = PrivateKeyBlockRegex().Replace(input, RedactedPlaceholder);
            result = PrivateKeyHeaderRegex().Replace(result, RedactedPlaceholder);
            result = AuthBearerRegex().Replace(result, $"$1{RedactedPlaceholder}");
            result = HaspraTokenRegex().Replace(result, RedactedPlaceholder);
            result = VaultraTokenRegex().Replace(result, RedactedPlaceholder);
            result = MuaraTokenRegex().Replace(result, RedactedPlaceholder);
            return result;
        }
        catch (RegexMatchTimeoutException)
        {
            return RedactedPlaceholder;
        }
    }
}
