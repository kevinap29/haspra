using System.Net;
using System.Text.Json;
using Haspra.Core.Common;
using Haspra.Core.Data;
using Haspra.Core.Data.Entities;
using Haspra.Core.Features.Audit;
using Haspra.Host.Services;
using Haspra.Security;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Haspra.Tests;

[Collection("HostEnvTests")]
public sealed class TelemetryAndSchemaV2Tests : IDisposable
{
    private readonly string _tempRoot;

    public TelemetryAndSchemaV2Tests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"haspra-pr4-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // Ignore temp cleanup locks on Windows
        }
    }

    [Fact]
    public async Task DbFirstSchemaInitializer_UpgradesLegacyV1DatabaseToV2_IdempotentlyPreservingExistingRows()
    {
        var dataDir = Path.Combine(_tempRoot, "legacy-v1-data");
        var cacheDir = Path.Combine(_tempRoot, "legacy-v1-cache");
        var paths = new HaspraPathProvider(dataDir, cacheDir);
        paths.EnsureDirectoriesExist();

        // 1. Seed a genuine v1.0.x SQLite database (user_version = 1, without raw_bytes/returned_bytes)
        await using (var conn = new SqliteConnection($"Data Source={paths.DatabaseFilePath};Mode=ReadWriteCreate;Pooling=False"))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                PRAGMA journal_mode = WAL;
                CREATE TABLE workspaces (
                    alias TEXT PRIMARY KEY NOT NULL,
                    root_path TEXT NOT NULL,
                    enabled INTEGER NOT NULL DEFAULT 1,
                    policy TEXT NOT NULL DEFAULT 'AskApprove',
                    auto_approve_override TEXT NOT NULL DEFAULT 'FollowGlobal',
                    protected_branches_json TEXT NOT NULL DEFAULT '["main"]',
                    created_utc TEXT NOT NULL,
                    updated_utc TEXT NOT NULL
                );
                CREATE TABLE audit_entries (
                    id TEXT PRIMARY KEY NOT NULL,
                    timestamp_utc TEXT NOT NULL,
                    request_id TEXT NOT NULL,
                    tool TEXT NOT NULL,
                    workspace TEXT NOT NULL,
                    decision TEXT NOT NULL,
                    gate INTEGER NOT NULL,
                    error_code TEXT NULL,
                    duration_ms INTEGER NOT NULL DEFAULT 0,
                    summary TEXT NOT NULL,
                    details_json TEXT NOT NULL
                );
                INSERT INTO audit_entries (id, timestamp_utc, request_id, tool, workspace, decision, gate, error_code, duration_ms, summary, details_json)
                VALUES ('legacy-row-1', '2026-12-25T10:00:00Z', 'req-old', 'batch_search', 'demo', 'ALLOWED', 5, NULL, 12, 'Legacy entry', '{"decisionReason":"ok"}');
                PRAGMA user_version = 1;
                """;
            await cmd.ExecuteNonQueryAsync();
        }

        // 2. Run DbFirstSchemaInitializer twice to verify idempotent v1 -> v2 migration
        var dbOptions = new DbContextOptionsBuilder<HaspraDbContext>()
            .UseSqlite($"Data Source={paths.DatabaseFilePath};Mode=ReadWriteCreate;Pooling=False")
            .Options;
        IDbContextFactory<HaspraDbContext> dbFactory = new SimpleDbContextFactory(dbOptions);
        var pathGuard = new WorkspacePathGuard(paths);
        var opts = Options.Create(new HaspraOptions());
        var initializer = new DbFirstSchemaInitializer(dbFactory, paths, pathGuard, opts, NullLogger<DbFirstSchemaInitializer>.Instance);

        await initializer.InitializeAsync();
        await initializer.InitializeAsync();

        // 3. Assert user_version == 2 and legacy row intact with 0 defaults for new columns
        await using (var conn = new SqliteConnection($"Data Source={paths.DatabaseFilePath};Mode=ReadOnly;Pooling=False"))
        {
            await conn.OpenAsync();
            await using var verCmd = conn.CreateCommand();
            verCmd.CommandText = "PRAGMA user_version;";
            var userVersion = Convert.ToInt64(await verCmd.ExecuteScalarAsync());
            Assert.Equal(2L, userVersion);
        }

        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            var legacy = await db.AuditEntries.SingleAsync(a => a.Id == "legacy-row-1");
            Assert.Equal("batch_search", legacy.Tool);
            Assert.Equal(0L, legacy.RawBytes);
            Assert.Equal(0L, legacy.ReturnedBytes);
        }
    }

    [Fact]
    public async Task GetTokenSavingsTelemetryHandler_AggregatesSavedBytesTokensAndSpillsAccurately()
    {
        var dataDir = Path.Combine(_tempRoot, "telemetry-data");
        var cacheDir = Path.Combine(_tempRoot, "telemetry-cache");
        var paths = new HaspraPathProvider(dataDir, cacheDir);
        var dbOptions = new DbContextOptionsBuilder<HaspraDbContext>()
            .UseSqlite($"Data Source={paths.DatabaseFilePath};Mode=ReadWriteCreate;Pooling=False")
            .Options;
        IDbContextFactory<HaspraDbContext> dbFactory = new SimpleDbContextFactory(dbOptions);
        var pathGuard = new WorkspacePathGuard(paths);
        var opts = Options.Create(new HaspraOptions());
        var initializer = new DbFirstSchemaInitializer(dbFactory, paths, pathGuard, opts, NullLogger<DbFirstSchemaInitializer>.Instance);
        await initializer.InitializeAsync();

        var nowIso = DateTime.UtcNow.ToString("O");
        var oldIso = DateTime.UtcNow.AddDays(-60).ToString("O");

        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            db.AuditEntries.AddRange(
                new AuditEntryEntity
                {
                    Id = "t1",
                    TimestampUtc = nowIso,
                    RequestId = "r1",
                    Tool = "batch_search",
                    Workspace = "demo",
                    Decision = "ALLOWED",
                    Gate = 5,
                    DurationMs = 20,
                    Summary = "search 1",
                    DetailsJson = "{\"decisionReason\":\"ok\",\"spillId\":\"sp_20261226_aabbccdd\"}",
                    RawBytes = 40_000,
                    ReturnedBytes = 8_000
                },
                new AuditEntryEntity
                {
                    Id = "t2",
                    TimestampUtc = nowIso,
                    RequestId = "r2",
                    Tool = "read_slices",
                    Workspace = "demo",
                    Decision = "ALLOWED",
                    Gate = 5,
                    DurationMs = 15,
                    Summary = "read 1",
                    DetailsJson = "{\"decisionReason\":\"ok\"}",
                    RawBytes = 10_000,
                    ReturnedBytes = 2_000
                },
                new AuditEntryEntity
                {
                    Id = "t-expired",
                    TimestampUtc = oldIso,
                    RequestId = "r3",
                    Tool = "run_checks",
                    Workspace = "demo",
                    Decision = "ALLOWED",
                    Gate = 5,
                    DurationMs = 50,
                    Summary = "old run",
                    DetailsJson = "{}",
                    RawBytes = 99_999,
                    ReturnedBytes = 1_000
                });
            await db.SaveChangesAsync();
        }

        var handler = new GetTokenSavingsTelemetryHandler(dbFactory);
        var res = await handler.HandleAsync(new GetTokenSavingsTelemetryQuery(Days: 30));

        Assert.True(res.IsSuccess, res.Error?.Message);
        var summary = res.Value!;
        Assert.Equal(30, summary.WindowDays);
        Assert.Equal(2, summary.TotalCalls);
        Assert.Equal(2, summary.BudgetedCalls);
        Assert.Equal(1, summary.SpillCount);
        Assert.Equal(50_000L, summary.TotalRawBytes);
        Assert.Equal(10_000L, summary.TotalReturnedBytes);
        Assert.Equal(40_000L, summary.SavedBytes);
        Assert.Equal(80.0, summary.SavingsPercent);
        Assert.Equal(10_000L, summary.EstimatedTokensSaved);
        Assert.Equal(2, summary.ByTool.Count);
        Assert.Equal("batch_search", summary.ByTool[0].Tool);
        Assert.Equal(32_000L, summary.ByTool[0].SavedBytes);
    }

    [Fact]
    public async Task AdminApi_TelemetryAndStateEndpoints_ExposeTelemetryAndOption1AHostFields()
    {
        var dataDir = Path.Combine(_tempRoot, "api-data");
        var wsDir = Path.Combine(_tempRoot, "api-ws");
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(wsDir);

        var cfg = new HaspraOptions
        {
            SdlcBundlePath = null,
            UseBuiltInSdlcPack = null, // Option 1A legacy state
            Workspaces = [new WorkspaceSeedOptions { Alias = "demo", RootPath = wsDir }]
        };
        await File.WriteAllTextAsync(
            Path.Combine(dataDir, "config.json"),
            JsonSerializer.Serialize(cfg, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));

        var prevEnv = Environment.GetEnvironmentVariable("HASPRA_DATA_DIR");
        Environment.SetEnvironmentVariable("HASPRA_DATA_DIR", dataDir);
        try
        {
            using var factory = new WebApplicationFactory<Program>();
            var client = factory.CreateClient();

            using var stateRes = await client.GetAsync("http://127.0.0.1:5101/admin/api/state");
            Assert.Equal(HttpStatusCode.OK, stateRes.StatusCode);
            using var stateDoc = JsonDocument.Parse(await stateRes.Content.ReadAsStringAsync());
            Assert.True(stateDoc.RootElement.TryGetProperty("telemetry", out var telemetryEl));
            Assert.Equal(30, telemetryEl.GetProperty("windowDays").GetInt32());
            Assert.True(stateDoc.RootElement.GetProperty("host").GetProperty("builtInSdlcPackAvailable").GetBoolean());

            using var telRes = await client.GetAsync("http://127.0.0.1:5101/admin/api/telemetry?days=7");
            Assert.Equal(HttpStatusCode.OK, telRes.StatusCode);
            using var telDoc = JsonDocument.Parse(await telRes.Content.ReadAsStringAsync());
            Assert.Equal(7, telDoc.RootElement.GetProperty("windowDays").GetInt32());
        }
        finally
        {
            Environment.SetEnvironmentVariable("HASPRA_DATA_DIR", prevEnv);
        }
    }

    [Fact]
    public void GlamaPackagingAndCodeQlWorkflow_ExistWithValidStructure()
    {
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

        var glamaJsonPath = Path.Combine(repoRoot, "glama.json");
        Assert.True(File.Exists(glamaJsonPath));
        using (var doc = JsonDocument.Parse(File.ReadAllText(glamaJsonPath)))
        {
            Assert.Equal("https://glama.ai/mcp/schemas/server.json", doc.RootElement.GetProperty("$schema").GetString());
            Assert.Contains("kevinap29", doc.RootElement.GetProperty("maintainers").EnumerateArray().Select(e => e.GetString()));
        }

        var dockerfilePath = Path.Combine(repoRoot, "deploy", "glama.Dockerfile");
        Assert.True(File.Exists(dockerfilePath));
        var dockerText = File.ReadAllText(dockerfilePath);
        Assert.Contains("--stdio", dockerText, StringComparison.Ordinal);
        Assert.Contains("USER haspra", dockerText, StringComparison.Ordinal);
        Assert.Contains("io.modelcontextprotocol.server.name=\"io.github.kevinap29/haspra\"", dockerText, StringComparison.Ordinal);

        var serverJsonPath = Path.Combine(repoRoot, "server.json");
        Assert.True(File.Exists(serverJsonPath));
        using (var serverDoc = JsonDocument.Parse(File.ReadAllText(serverJsonPath)))
        {
            Assert.Equal("io.github.kevinap29/haspra", serverDoc.RootElement.GetProperty("name").GetString());
            Assert.Equal(HaspraVersion.FallbackVersion, serverDoc.RootElement.GetProperty("version").GetString());
            var description = serverDoc.RootElement.GetProperty("description").GetString();
            Assert.False(string.IsNullOrWhiteSpace(description));
            Assert.InRange(description!.Length, 1, 100);
            var pkg = serverDoc.RootElement.GetProperty("packages")[0];
            Assert.Equal("oci", pkg.GetProperty("registryType").GetString());
            Assert.Equal($"ghcr.io/kevinap29/haspra:{HaspraVersion.FallbackVersion}", pkg.GetProperty("identifier").GetString());
        }

        var codeqlPath = Path.Combine(repoRoot, ".github", "workflows", "codeql.yml");
        Assert.True(File.Exists(codeqlPath));
        var codeqlText = File.ReadAllText(codeqlPath);
        Assert.Contains("git init --object-format=sha256", codeqlText, StringComparison.Ordinal);
        Assert.Contains("github/codeql-action/init@", codeqlText, StringComparison.Ordinal);
    }

    private sealed class SimpleDbContextFactory(DbContextOptions<HaspraDbContext> options) : IDbContextFactory<HaspraDbContext>
    {
        public HaspraDbContext CreateDbContext() => new(options);
    }
}
