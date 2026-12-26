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

            await EnsureSchemaV2MigrationsAsync(conn, ct).ConfigureAwait(false);
        }
        finally
        {
            await db.Database.CloseConnectionAsync().ConfigureAwait(false);
        }

        ApplyUnixPermissionsIfNeeded();
        await SeedInitialWorkspacesIfEmptyAsync(ct).ConfigureAwait(false);
        await CanonicalizeExistingWorkspacesAsync(ct).ConfigureAwait(false);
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

            var canonicalRootPath = guard.ResolvedFullPath ?? Path.GetFullPath(seed.RootPath);

            db.Workspaces.Add(new WorkspaceEntity
            {
                Alias = seed.Alias,
                RootPath = canonicalRootPath,
                Enabled = seed.Enabled,
                Policy = seed.Policy,
                AutoApproveOverride = seed.AutoApproveOverride,
                ProtectedBranchesJson = JsonSerializer.Serialize(
                    seed.ProtectedBranches is null
                        ? WorkspaceSeedOptions.DefaultProtectedBranches
                        : HaspraOptions.NormalizeDistinctStrings(seed.ProtectedBranches)),
                CreatedUtc = now,
                UpdatedUtc = now
            });
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        logger.LogInformation("Seeded {Count} initial workspace(s) from config.json", seeds.Count);
    }

    private async Task CanonicalizeExistingWorkspacesAsync(CancellationToken ct)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var workspaces = await db.Workspaces.ToListAsync(ct).ConfigureAwait(false);
        if (workspaces.Count == 0)
        {
            return;
        }

        var changedCount = 0;
        var nowUtc = DateTime.UtcNow.ToString("O");
        foreach (var ws in workspaces)
        {
            var guard = pathGuard.ValidateWorkspaceRootPath(ws.RootPath);
            if (!guard.IsAllowed)
            {
                logger.LogWarning(
                    "Existing workspace '{Alias}' failed Gate 2 root path validation ({ErrorCode}): {Message}. Skipping canonicalization; SecurityGateBehavior will block runtime access.",
                    ws.Alias,
                    guard.Error?.ErrorCode,
                    guard.Error?.Message);
                continue;
            }

            var canonicalRoot = guard.ResolvedFullPath;
            if (!string.IsNullOrEmpty(canonicalRoot) &&
                !string.Equals(ws.RootPath, canonicalRoot, StringComparison.Ordinal))
            {
                ws.RootPath = canonicalRoot;
                ws.UpdatedUtc = nowUtc;
                changedCount++;
            }
        }

        if (changedCount > 0)
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            logger.LogInformation("Canonicalized root path for {Count} existing workspace(s) on startup.", changedCount);
        }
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

    private static async Task EnsureSchemaV2MigrationsAsync(System.Data.Common.DbConnection conn, CancellationToken ct)
    {
        var existingCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using (var infoCmd = conn.CreateCommand())
        {
            infoCmd.CommandText = "PRAGMA table_info(audit_entries);";
            await using var reader = await infoCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                if (!reader.IsDBNull(1))
                {
                    existingCols.Add(reader.GetString(1));
                }
            }
        }

        if (!existingCols.Contains("raw_bytes"))
        {
            await using var alterRaw = conn.CreateCommand();
            alterRaw.CommandText = "ALTER TABLE audit_entries ADD COLUMN raw_bytes INTEGER NOT NULL DEFAULT 0;";
            await alterRaw.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        if (!existingCols.Contains("returned_bytes"))
        {
            await using var alterRet = conn.CreateCommand();
            alterRet.CommandText = "ALTER TABLE audit_entries ADD COLUMN returned_bytes INTEGER NOT NULL DEFAULT 0;";
            await alterRet.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await using var verCmd = conn.CreateCommand();
        verCmd.CommandText = "PRAGMA user_version = 2;";
        await verCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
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
