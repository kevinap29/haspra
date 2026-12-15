using System.Text.Json;
using Haspra.Core.Common;
using Microsoft.Extensions.Options;

namespace Haspra.Host.Cli;

public static class CliCommandHandler
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static async Task<int?> TryHandleAsync(
        string[] args,
        IHaspraPathProvider pathProvider,
        IBearerTokenAuthService authService,
        IOptions<HaspraOptions> options,
        CancellationToken ct = default)
    {
        if (args.Length == 0) return null;

        var cmd = args[0].Trim().ToLowerInvariant();
        if (cmd == "init")
        {
            pathProvider.EnsureDirectoriesExist();
            if (!File.Exists(pathProvider.ConfigFilePath))
            {
                var json = JsonSerializer.Serialize(new { Haspra = new HaspraOptions() }, JsonOptions);
                await File.WriteAllTextAsync(pathProvider.ConfigFilePath, json, ct).ConfigureAwait(false);
                Console.WriteLine($"Created default config at: {pathProvider.ConfigFilePath}");
            }
            else
            {
                Console.WriteLine($"Config already exists at: {pathProvider.ConfigFilePath}");
            }

            var bootstrap = await authService.EnsureInitializedAsync(ct).ConfigureAwait(false);
            PrintBootstrapSecretsIfCreated(bootstrap);
            return 0;
        }

        if (cmd == "check-config")
        {
            var result = new HaspraOptionsValidator().Validate(null, options.Value);
            if (result.Failed)
            {
                Console.Error.WriteLine("Configuration validation failed:");
                foreach (var failure in result.Failures ?? []) Console.Error.WriteLine($"  - {failure}");
                return 1;
            }
            Console.WriteLine("Configuration is valid.");
            return 0;
        }

        return null;
    }

    public static void PrintBootstrapSecretsIfCreated(SecretBootstrapResult bootstrap)
    {
        if (!bootstrap.WasCreated) return;
        Console.WriteLine("============================================================");
        Console.WriteLine("HASPRA FIRST-RUN CREDENTIALS (SHOWN ONCE — SAVE SECURELY!)");
        Console.WriteLine("============================================================");
        Console.WriteLine($"OAuth Client ID     : {bootstrap.OAuthClientId}");
        Console.WriteLine($"OAuth Client Secret : {bootstrap.PlaintextOAuthClientSecret}");
        Console.WriteLine($"Static Bearer PAT   : {bootstrap.PlaintextStaticPat}");
        Console.WriteLine("============================================================");
    }
}
