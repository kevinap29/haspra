using System.Reflection;
using System.Text.Json;
using Haspra.Core.Common;
using Haspra.Core.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Haspra.Core.Data;

public sealed class DbFirstSchemaInitializer(
    IDbContextFactory<HaspraDbContext> dbContextFactory,
    IHaspraPathProvider pathProvider,
    IWorkspacePathGuard pathGuard,
    IOptions<HaspraOptions> options,
    ILogger<DbFirstSchemaInitializer> logger)
{
    public async Task InitializeAsync(CancellationToken ct = default)
    {
        pathProvider.EnsureDirectoriesExist();

        var schemaSql = LoadEmbeddedSchemaSql();
        await using var db = await dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await db.Database.OpenConnectionAsync(ct).ConfigureAwait(false);

        try
        {
            var statements = schemaSql
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(s => !string.IsNullOrWhiteSpace(s));

            var conn = db.Database.GetDbConnection();
            foreach (var stmt in statements)
            {
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = stmt + ";";
                await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
        }
        finally
        {
            await db.Database.CloseConnectionAsync().ConfigureAwait(false);
        }

        ApplyUnixPermissionsIfNeeded();
        await SeedInitialWorkspacesIfEmptyAsync(ct).ConfigureAwait(false);
        logger.LogInformation("Haspra SQLite DB-First schema initialized at {DbPath}", pathProvider.DatabaseFilePath);
    }

    private async Task SeedInitialWorkspacesIfEmptyAsync(CancellationToken ct)
    {
        var seeds = options.Value.Workspaces;
        if (seeds.Count == 0)
        {
            return;
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        if (await db.Workspaces.AnyAsync(ct).ConfigureAwait(false))
        {
            return;
        }

        var now = DateTime.UtcNow.ToString("O");
        foreach (var seed in seeds)
        {
            var guard = pathGuard.ValidateWorkspaceRootPath(seed.RootPath);
            if (!guard.IsAllowed)
            {
                throw new InvalidOperationException(
                    $"Workspace seed '{seed.Alias}' failed Gate 2 path validation ({guard.Error?.ErrorCode}): {guard.Error?.Message}");
            }

            db.Workspaces.Add(new WorkspaceEntity
            {
                Alias = seed.Alias,
                RootPath = seed.RootPath,
                Enabled = seed.Enabled,
                Policy = seed.Policy,
                AutoApproveOverride = seed.AutoApproveOverride,
                ProtectedBranchesJson = JsonSerializer.Serialize(
                    seed.ProtectedBranches.Count > 0 ? seed.ProtectedBranches : ["main", "master", "production"]),
                CreatedUtc = now,
                UpdatedUtc = now
            });
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        logger.LogInformation("Seeded {Count} initial workspace(s) from config.json", seeds.Count);
    }

    private void ApplyUnixPermissionsIfNeeded()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            if (Directory.Exists(pathProvider.DataDirectory))
            {
                File.SetUnixFileMode(
                    pathProvider.DataDirectory,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            if (File.Exists(pathProvider.DatabaseFilePath))
            {
                File.SetUnixFileMode(
                    pathProvider.DatabaseFilePath,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not apply strict Unix file permissions to SQLite database.");
        }
    }

    private static string LoadEmbeddedSchemaSql()
    {
        var asm = Assembly.GetExecutingAssembly();
        var resourceName = asm.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith("schema.sql", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("Embedded resource 'schema.sql' was not found in Haspra.Core.");

        using var stream = asm.GetManifestResourceStream(resourceName)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
