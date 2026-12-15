using System.Diagnostics;

namespace Haspra.Execution;

internal static class ProcessEnvironmentSanitizer
{
    private static readonly string[] SensitivePrefixes =
    [
        "HASPRA_",
        "AWS_",
        "AZURE_",
        "OPENAI_",
        "GEMINI_",
        "CLOUDFLARE_",
        "ANTHROPIC_",
        "GOOGLE_API_"
    ];

    private static readonly HashSet<string> SensitiveExactKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "GITHUB_TOKEN",
        "GH_TOKEN",
        "NPM_TOKEN",
        "NUGET_API_KEY"
    };

    public static void Sanitize(ProcessStartInfo psi)
    {
        var keysToRemove = psi.Environment.Keys
            .Where(IsSensitiveKey)
            .ToList();

        foreach (var key in keysToRemove)
        {
            psi.Environment.Remove(key);
        }
    }

    private static bool IsSensitiveKey(string key)
    {
        if (SensitiveExactKeys.Contains(key)) return true;
        foreach (var prefix in SensitivePrefixes)
        {
            if (key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }
}
