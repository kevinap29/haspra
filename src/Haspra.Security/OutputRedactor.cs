using System.Text.RegularExpressions;
using Haspra.Core.Common;

namespace Haspra.Security;

public sealed partial class OutputRedactor : IOutputRedactor
{
    private const string RedactedPlaceholder = "[REDACTED]";

    [GeneratedRegex(@"haspra_(?:live|at|rt|secret|code|poll)_[A-Za-z0-9_\-]+", RegexOptions.Compiled)]
    private static partial Regex HaspraTokenRegex();

    [GeneratedRegex(@"(?i)(Authorization\s*:\s*Bearer\s+)[A-Za-z0-9._\-~+/=]+", RegexOptions.Compiled)]
    private static partial Regex AuthBearerRegex();

    [GeneratedRegex(@"-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----[\s\S]*?-----END [A-Z0-9 ]*PRIVATE KEY-----", RegexOptions.Compiled)]
    private static partial Regex PrivateKeyBlockRegex();

    [GeneratedRegex(@"-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----", RegexOptions.Compiled)]
    private static partial Regex PrivateKeyHeaderRegex();

    public string Redact(string input)
    {
        if (string.IsNullOrEmpty(input)) return input;
        var result = PrivateKeyBlockRegex().Replace(input, RedactedPlaceholder);
        result = PrivateKeyHeaderRegex().Replace(result, RedactedPlaceholder);
        result = AuthBearerRegex().Replace(result, $"$1{RedactedPlaceholder}");
        result = HaspraTokenRegex().Replace(result, RedactedPlaceholder);
        return result;
    }
}
