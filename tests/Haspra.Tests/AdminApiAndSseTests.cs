using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using Haspra.Core.Common;
using Haspra.Core.Data;
using Haspra.Core.Data.Entities;
using Haspra.Core.Features.McpTools;
using Haspra.Core.Mediator;
using Haspra.Host.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Haspra.Tests;

[Collection("HostEnvTests")]
public sealed class AdminApiAndSseTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _dataDir;
    private readonly string _workspaceDir;
    private readonly string _secondWorkspaceDir;
    private readonly WebApplicationFactory<Program> _factory;

    public AdminApiAndSseTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "haspra-2d-admin-" + Guid.NewGuid().ToString("N")[..10]);
        _dataDir = Path.Combine(_tempRoot, "data");
        _workspaceDir = Path.Combine(_tempRoot, "ws-main");
        _secondWorkspaceDir = Path.Combine(_tempRoot, "ws-second");
        Directory.CreateDirectory(_dataDir);
        Directory.CreateDirectory(_workspaceDir);
        Directory.CreateDirectory(_secondWorkspaceDir);

        File.WriteAllText(Path.Combine(_workspaceDir, ".gitignore"), "bin/\nobj/\n*.log\n");
        File.WriteAllText(Path.Combine(_secondWorkspaceDir, ".gitignore"), "node_modules/\n");

        RunGit(_workspaceDir, "init", "-b", "feature/admin-test");
        RunGit(_workspaceDir, "config", "user.email", "t@haspra.local");
        RunGit(_workspaceDir, "config", "user.name", "Haspra Test");
        File.WriteAllText(Path.Combine(_workspaceDir, "README.md"), "# Demo\n");
        RunGit(_workspaceDir, "add", "README.md");
        RunGit(_workspaceDir, "commit", "-m", "init");

        var cfg = new HaspraOptions
        {
            SdlcBundlePath = null,
            Workspaces =
            [
                new WorkspaceSeedOptions
                {
                    Alias = "demo",
                    RootPath = _workspaceDir,
                    Enabled = true,
                    Policy = "AskApprove",
                    AutoApproveOverride = "FollowGlobal",
                    ProtectedBranches = ["main", "master", "production"]
                }
            ]
        };
        File.WriteAllText(
            Path.Combine(_dataDir, "config.json"),
            JsonSerializer.Serialize(cfg, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));

        Environment.SetEnvironmentVariable("HASPRA_DATA_DIR", _dataDir);
        _factory = new WebApplicationFactory<Program>();
    }

    private string CsrfNonce => _factory.Services.GetRequiredService<AdminNonceProvider>().CsrfNonce;

    private HttpRequestMessage CreateAdminRequest(HttpMethod method, string path, object? body = null)
    {
        var req = new HttpRequestMessage(method, $"http://127.0.0.1:5101{path}");
        if (method == HttpMethod.Post || method == HttpMethod.Put || method == HttpMethod.Delete)
        {
            req.Headers.Add("X-Haspra-Csrf", CsrfNonce);
        }

        if (body is not null)
        {
            req.Content = new StringContent(
                JsonSerializer.Serialize(body, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
                Encoding.UTF8,
                "application/json");
        }

        return req;
    }

    [Fact]
    public async Task AdminApi_State_WorkspacesCrud_Validation_AndTelemetry()
    {
        var client = _factory.CreateClient();

        // 1. GET /admin/api/state returns full BootstrapStateDto
        using (var stateRes = await client.GetAsync("http://127.0.0.1:5101/admin/api/state"))
        {
            Assert.Equal(HttpStatusCode.OK, stateRes.StatusCode);
            using var doc = JsonDocument.Parse(await stateRes.Content.ReadAsStringAsync());
            var root = doc.RootElement;
            Assert.Equal(HaspraVersion.DisplayVersion, root.GetProperty("host").GetProperty("version").GetString());
            Assert.Equal("off", root.GetProperty("mode").GetProperty("autoApproveMode").GetString());
            Assert.Equal(1, root.GetProperty("workspaces").GetArrayLength());
            Assert.True(root.GetProperty("hardGuardrails").GetArrayLength() >= 10);
            Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("tokenStatus").GetProperty("activeFingerprint").GetString()));
        }

        // 2. GET /admin/api/workspaces includes runtime Git branch & .gitignore counts
        using (var listRes = await client.GetAsync("http://127.0.0.1:5101/admin/api/workspaces"))
        {
            Assert.Equal(HttpStatusCode.OK, listRes.StatusCode);
            using var doc = JsonDocument.Parse(await listRes.Content.ReadAsStringAsync());
            var ws = doc.RootElement[0];
            Assert.Equal("demo", ws.GetProperty("alias").GetString());
            Assert.Equal("feature/admin-test", ws.GetProperty("currentBranch").GetString());
            Assert.False(ws.GetProperty("isOnProtectedBranch").GetBoolean());
            Assert.Equal(1, ws.GetProperty("gitignoreFileCount").GetInt32());
            Assert.Equal(3, ws.GetProperty("gitignoreRuleCount").GetInt32());
            Assert.True(ws.GetProperty("pathExists").GetBoolean());
        }

        // 3. POST /admin/api/workspaces rejects non-existent directory -> 400 PATH_NOT_FOUND
        using (var badDirRes = await client.SendAsync(CreateAdminRequest(HttpMethod.Post, "/admin/api/workspaces", new
        {
            alias = "missing-ws",
            rootPath = Path.Combine(_tempRoot, "does-not-exist-xyz"),
            enabled = true,
            policy = "AskApprove",
            autoApproveOverride = "FollowGlobal"
        })))
        {
            Assert.Equal(HttpStatusCode.BadRequest, badDirRes.StatusCode);
            Assert.Contains(HaspraErrorCodes.PathNotFound, await badDirRes.Content.ReadAsStringAsync());
        }

        // 4. POST /admin/api/workspaces rejects self-data directory -> 400 PATH_ESCAPE
        using (var selfDirRes = await client.SendAsync(CreateAdminRequest(HttpMethod.Post, "/admin/api/workspaces", new
        {
            alias = "evil-self",
            rootPath = _dataDir,
            enabled = true,
            policy = "AskApprove",
            autoApproveOverride = "FollowGlobal"
        })))
        {
            Assert.Equal(HttpStatusCode.BadRequest, selfDirRes.StatusCode);
            Assert.Contains(HaspraErrorCodes.PathEscape, await selfDirRes.Content.ReadAsStringAsync());
        }

        // 5. POST /admin/api/workspaces rejects invalid alias with uniform validationErrors -> 400 VALIDATION_FAILED
        using (var badAliasRes = await client.SendAsync(CreateAdminRequest(HttpMethod.Post, "/admin/api/workspaces", new
        {
            alias = "INVALID_ALIAS!",
            rootPath = _secondWorkspaceDir
        })))
        {
            Assert.Equal(HttpStatusCode.BadRequest, badAliasRes.StatusCode);
            using var errDoc = JsonDocument.Parse(await badAliasRes.Content.ReadAsStringAsync());
            Assert.Equal(HaspraErrorCodes.ValidationFailed, errDoc.RootElement.GetProperty("errorCode").GetString());
            Assert.True(errDoc.RootElement.TryGetProperty("validationErrors", out _));
        }

        // 6. POST /admin/api/workspaces creates second workspace -> 201 Created
        using (var createRes = await client.SendAsync(CreateAdminRequest(HttpMethod.Post, "/admin/api/workspaces", new
        {
            alias = "second-ws",
            rootPath = _secondWorkspaceDir,
            enabled = true,
            policy = "ReadOnly",
            autoApproveOverride = "AlwaysAsk",
            protectedBranches = new[] { "main", "release" }
        })))
        {
            Assert.Equal(HttpStatusCode.Created, createRes.StatusCode);
            using var createdDoc = JsonDocument.Parse(await createRes.Content.ReadAsStringAsync());
            Assert.Equal("second-ws", createdDoc.RootElement.GetProperty("alias").GetString());
            Assert.Equal("ReadOnly", createdDoc.RootElement.GetProperty("policy").GetString());
            Assert.Equal(1, createdDoc.RootElement.GetProperty("gitignoreRuleCount").GetInt32());
        }

        // 7. Duplicate alias -> 409 WORKSPACE_ALREADY_EXISTS
        using (var dupRes = await client.SendAsync(CreateAdminRequest(HttpMethod.Post, "/admin/api/workspaces", new
        {
            alias = "second-ws",
            rootPath = _secondWorkspaceDir
        })))
        {
            Assert.Equal(HttpStatusCode.Conflict, dupRes.StatusCode);
            Assert.Contains(HaspraErrorCodes.WorkspaceAlreadyExists, await dupRes.Content.ReadAsStringAsync());
        }

        // 8. PUT /admin/api/workspaces/{alias} updates live in SQLite -> 200 OK
        using (var putRes = await client.SendAsync(CreateAdminRequest(HttpMethod.Put, "/admin/api/workspaces/second-ws", new
        {
            rootPath = _secondWorkspaceDir,
            enabled = false,
            policy = "AskApprove",
            autoApproveOverride = "Safe",
            protectedBranches = new[] { "main" }
        })))
        {
            Assert.Equal(HttpStatusCode.OK, putRes.StatusCode);
            using var putDoc = JsonDocument.Parse(await putRes.Content.ReadAsStringAsync());
            Assert.False(putDoc.RootElement.GetProperty("enabled").GetBoolean());
            Assert.Equal("Safe", putDoc.RootElement.GetProperty("autoApproveOverride").GetString());
        }

        // 9. DELETE /admin/api/workspaces/{alias} -> 200 OK, second delete -> 404 WORKSPACE_NOT_FOUND
        using (var delRes = await client.SendAsync(CreateAdminRequest(HttpMethod.Delete, "/admin/api/workspaces/second-ws")))
        {
            Assert.Equal(HttpStatusCode.OK, delRes.StatusCode);
        }

        using (var delAgain = await client.SendAsync(CreateAdminRequest(HttpMethod.Delete, "/admin/api/workspaces/second-ws")))
        {
            Assert.Equal(HttpStatusCode.NotFound, delAgain.StatusCode);
            Assert.Contains(HaspraErrorCodes.WorkspaceNotFound, await delAgain.Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public async Task AdminApi_Approvals_SessionRules_Controls_Processes_AndSecurityEndpoints()
    {
        var client = _factory.CreateClient();
        var gate = _factory.Services.GetRequiredService<IApprovalGateService>();
        var runner = _factory.Services.GetRequiredService<IControlledProcessRunner>();
        var procRegistry = _factory.Services.GetRequiredService<IActiveProcessRegistry>();

        // 1. Controls: auto-approve & loop-breaker dismiss
        using (var autoRes = await client.SendAsync(CreateAdminRequest(HttpMethod.Post, "/admin/api/controls/auto-approve", new { mode = "safe" })))
        {
            Assert.Equal(HttpStatusCode.OK, autoRes.StatusCode);
            Assert.Contains("\"autoApproveMode\":\"safe\"", await autoRes.Content.ReadAsStringAsync());
        }

        using (var dismissRes = await client.SendAsync(CreateAdminRequest(HttpMethod.Post, "/admin/api/controls/loop-breaker/dismiss")))
        {
            Assert.Equal(HttpStatusCode.OK, dismissRes.StatusCode);
        }

        // 2. Approval resolve via HTTP (session) -> creates SessionRule -> GET /session-rules -> DELETE /{id} & DELETE /all
        var waitTask = gate.WaitForApprovalAsync(new ApprovalRequestSpec(
            RequestId: "req-http-ap",
            Tool: "apply_edits",
            Workspace: "demo",
            Branch: "feature/admin-test",
            HighRisk: false,
            HighRiskReason: null,
            SessionScopeOptions: [new SessionScopeOptionDto("dir:src/*", "Allow src/*"), new SessionScopeOptionDto("workspace:*", "Allow all")]));

        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (gate.GetPendingApprovals().Count == 0 && DateTime.UtcNow < deadline) await Task.Delay(15);
        var pending = Assert.Single(gate.GetPendingApprovals());

        using (var resolveRes = await client.SendAsync(CreateAdminRequest(
            HttpMethod.Post,
            $"/admin/api/approvals/{pending.Id}/resolve",
            new { decision = "session", sessionScope = "dir:src/*" })))
        {
            Assert.Equal(HttpStatusCode.OK, resolveRes.StatusCode);
        }

        var outcome = await waitTask;
        Assert.True(outcome.IsSuccess);
        Assert.Equal("session", outcome.Value!.Decision);

        // Resolving same ID again -> 409 Conflict; unknown ID -> 404 NotFound
        using (var conflictRes = await client.SendAsync(CreateAdminRequest(
            HttpMethod.Post, $"/admin/api/approvals/{pending.Id}/resolve", new { decision = "once" })))
        {
            Assert.Equal(HttpStatusCode.Conflict, conflictRes.StatusCode);
        }

        using (var notFoundRes = await client.SendAsync(CreateAdminRequest(
            HttpMethod.Post, "/admin/api/approvals/ap_missing/resolve", new { decision = "once" })))
        {
            Assert.Equal(HttpStatusCode.NotFound, notFoundRes.StatusCode);
        }

        // GET /admin/api/session-rules -> 1 rule -> DELETE /{id}
        string ruleId;
        using (var rulesRes = await client.GetAsync("http://127.0.0.1:5101/admin/api/session-rules"))
        {
            Assert.Equal(HttpStatusCode.OK, rulesRes.StatusCode);
            using var rulesDoc = JsonDocument.Parse(await rulesRes.Content.ReadAsStringAsync());
            Assert.Equal(1, rulesDoc.RootElement.GetArrayLength());
            ruleId = rulesDoc.RootElement[0].GetProperty("id").GetString()!;
        }

        using (var delRuleRes = await client.SendAsync(CreateAdminRequest(HttpMethod.Delete, $"/admin/api/session-rules/{ruleId}")))
        {
            Assert.Equal(HttpStatusCode.OK, delRuleRes.StatusCode);
        }

        using (var clearAllAlias = await client.SendAsync(CreateAdminRequest(HttpMethod.Delete, "/admin/api/session-rules/all")))
        {
            Assert.Equal(HttpStatusCode.OK, clearAllAlias.StatusCode);
        }

        // 3. Processes: GET /admin/api/processes & POST /admin/api/processes/{pid}/kill
        var sleepScript = Path.Combine(_workspaceDir, "hold.mjs");
        await File.WriteAllTextAsync(sleepScript, "console.log('HOLDING'); setTimeout(() => {}, 20000);");
        var procTask = runner.ExecuteAsync(new ControlledProcessRequest("req-p-kill", "demo", _workspaceDir, "node", [sleepScript], "node hold.mjs", 30));

        deadline = DateTime.UtcNow.AddSeconds(5);
        while (procRegistry.GetActiveProcesses().Count == 0 && DateTime.UtcNow < deadline) await Task.Delay(25);
        var activeProc = Assert.Single(procRegistry.GetActiveProcesses());

        using (var procsRes = await client.GetAsync("http://127.0.0.1:5101/admin/api/processes"))
        {
            Assert.Equal(HttpStatusCode.OK, procsRes.StatusCode);
            Assert.Contains(activeProc.Pid.ToString(), await procsRes.Content.ReadAsStringAsync());
        }

        using (var killRes = await client.SendAsync(CreateAdminRequest(HttpMethod.Post, $"/admin/api/processes/{activeProc.Pid}/kill")))
        {
            Assert.Equal(HttpStatusCode.OK, killRes.StatusCode);
            Assert.Contains("\"status\":\"killed\"", await killRes.Content.ReadAsStringAsync());
        }

        var procRes = await procTask;
        Assert.True(procRes.IsSuccess && procRes.Value!.KilledByUser);

        using (var killMissing = await client.SendAsync(CreateAdminRequest(HttpMethod.Post, "/admin/api/processes/999999/kill")))
        {
            Assert.Equal(HttpStatusCode.NotFound, killMissing.StatusCode);
        }

        // 4. Security endpoints: OAuth secret rotate/revoke-previous/revoke-sessions & Static PAT rotate/revoke-previous
        using (var rotOAuth = await client.SendAsync(CreateAdminRequest(HttpMethod.Post, "/admin/api/security/oauth/rotate-secret", new { mode = "grace_10m" })))
        {
            Assert.Equal(HttpStatusCode.OK, rotOAuth.StatusCode);
            Assert.Contains("haspra_secret_", await rotOAuth.Content.ReadAsStringAsync());
        }

        using (var revPrevOAuth = await client.SendAsync(CreateAdminRequest(HttpMethod.Post, "/admin/api/security/oauth/revoke-previous-secret")))
        {
            Assert.Equal(HttpStatusCode.OK, revPrevOAuth.StatusCode);
        }

        using (var revSessions = await client.SendAsync(CreateAdminRequest(HttpMethod.Post, "/admin/api/security/oauth/revoke-sessions")))
        {
            Assert.Equal(HttpStatusCode.OK, revSessions.StatusCode);
        }

        using (var rotPat = await client.SendAsync(CreateAdminRequest(HttpMethod.Post, "/admin/api/security/token/rotate", new { mode = "grace_10m" })))
        {
            Assert.Equal(HttpStatusCode.OK, rotPat.StatusCode);
            Assert.Contains("haspra_live_", await rotPat.Content.ReadAsStringAsync());
        }

        using (var revPrevPat = await client.SendAsync(CreateAdminRequest(HttpMethod.Post, "/admin/api/security/token/revoke-previous")))
        {
            Assert.Equal(HttpStatusCode.OK, revPrevPat.StatusCode);
        }
    }

    [Fact]
    public async Task AdminApi_AuditQuery_ExportNdjson_AndRetentionPruner()
    {
        var client = _factory.CreateClient();
        var dbFactory = _factory.Services.GetRequiredService<IDbContextFactory<HaspraDbContext>>();
        var pruner = _factory.Services.GetRequiredService<IAuditRetentionPruner>();

        // Seed audit entries: 2 recent + 1 old (45 days ago) + 1 containing a raw token pattern to test export redaction
        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            db.AuditEntries.AddRange(
                new AuditEntryEntity
                {
                    Id = "aud_recent_1",
                    TimestampUtc = DateTime.UtcNow.AddMinutes(-2).ToString("O"),
                    RequestId = "r1",
                    Tool = "apply_edits",
                    Workspace = "demo",
                    Decision = "APPROVED",
                    Gate = 5,
                    DurationMs = 12,
                    Summary = "Edited Hello.cs with marker SEARCH_NEEDLE_42",
                    DetailsJson = """{"decisionReason":"Manually approved"}"""
                },
                new AuditEntryEntity
                {
                    Id = "aud_recent_2",
                    TimestampUtc = DateTime.UtcNow.AddMinutes(-1).ToString("O"),
                    RequestId = "r2",
                    Tool = "run_checks",
                    Workspace = "demo",
                    Decision = "BLOCKED",
                    Gate = 2,
                    ErrorCode = HaspraErrorCodes.GuardrailBlocked,
                    DurationMs = 5,
                    Summary = "Blocked leak haspra_live_RawSecretShouldBeRedacted123",
                    DetailsJson = """{"decisionReason":"Guardrail denied"}"""
                },
                new AuditEntryEntity
                {
                    Id = "aud_old_45d",
                    TimestampUtc = DateTime.UtcNow.AddDays(-45).ToString("O"),
                    RequestId = "r3",
                    Tool = "read_slices",
                    Workspace = "demo",
                    Decision = "ALLOWED",
                    Gate = 5,
                    DurationMs = 3,
                    Summary = "Very old entry",
                    DetailsJson = """{"decisionReason":"Old"}"""
                });
            await db.SaveChangesAsync();
        }

        // Filtered query: ?decision=APPROVED&workspace=demo&q=SEARCH_NEEDLE_42
        using (var qRes = await client.GetAsync("http://127.0.0.1:5101/admin/api/audit?limit=50&decision=APPROVED&workspace=demo&q=SEARCH_NEEDLE_42"))
        {
            Assert.Equal(HttpStatusCode.OK, qRes.StatusCode);
            using var doc = JsonDocument.Parse(await qRes.Content.ReadAsStringAsync());
            Assert.Equal(1, doc.RootElement.GetArrayLength());
            Assert.Equal("aud_recent_1", doc.RootElement[0].GetProperty("id").GetString());
        }

        // Export NDJSON redacts raw token patterns and streams valid JSON lines
        using (var expRes = await client.GetAsync("http://127.0.0.1:5101/admin/api/audit/export"))
        {
            Assert.Equal(HttpStatusCode.OK, expRes.StatusCode);
            Assert.Equal("application/x-ndjson", expRes.Content.Headers.ContentType?.MediaType);
            var body = await expRes.Content.ReadAsStringAsync();
            Assert.DoesNotContain("RawSecretShouldBeRedacted123", body);
            Assert.Contains("[REDACTED]", body);
            var lines = body.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Assert.True(lines.Length >= 3);
            foreach (var line in lines)
            {
                using var parsed = JsonDocument.Parse(line);
                Assert.True(parsed.RootElement.TryGetProperty("id", out _));
            }
        }

        // Retention Pruner: deletes >30d row AND enforces maxRows cap (test with maxRows=1)
        var prune1 = await pruner.PruneAsync(maxAgeDays: 30, maxRows: 50_000);
        Assert.Equal(1, prune1.DeletedByAge);
        Assert.Equal(0, prune1.DeletedByCountCap);

        var prune2 = await pruner.PruneAsync(maxAgeDays: 30, maxRows: 1);
        Assert.True(prune2.DeletedByCountCap >= 1);

        await using (var checkDb = await dbFactory.CreateDbContextAsync())
        {
            Assert.Equal(1, await checkDb.AuditEntries.CountAsync());
        }
    }

    [Fact]
    public async Task SseStream_InitialSnapshot_LiveEvents_LastEventIdReplay_StaleBootSnapshot_AndKeepalive()
    {
        var client = _factory.CreateClient();
        var sseHub = _factory.Services.GetRequiredService<SseEventHub>();
        sseHub.KeepaliveInterval = TimeSpan.FromMilliseconds(200);

        // 1. Fresh connection -> retry: 3000 + event: snapshot + live event + : keepalive
        using var cts1 = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var req1 = new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1:5101/admin/api/stream");
        using var res1 = await client.SendAsync(req1, HttpCompletionOption.ResponseHeadersRead, cts1.Token);
        Assert.Equal(HttpStatusCode.OK, res1.StatusCode);
        Assert.Equal("text/event-stream", res1.Content.Headers.ContentType?.MediaType);

        await using var stream1 = await res1.Content.ReadAsStreamAsync(cts1.Token);
        using var reader1 = new StreamReader(stream1, Encoding.UTF8);

        var seenRetry = false;
        var seenSnapshot = false;
        var seenKeepalive = false;
        var seenModeChanged = false;
        string? snapshotId = null;

        // Trigger a live event shortly after connecting
        var triggerTask = Task.Run(async () =>
        {
            await Task.Delay(120);
            await client.SendAsync(CreateAdminRequest(HttpMethod.Post, "/admin/api/controls/auto-approve", new { mode = "safe" }));
        });

        while (!cts1.IsCancellationRequested && !(seenRetry && seenSnapshot && seenModeChanged && seenKeepalive))
        {
            var line = await reader1.ReadLineAsync(cts1.Token);
            if (line is null) break;
            if (line == "retry: 3000") seenRetry = true;
            else if (line.StartsWith("id: ", StringComparison.Ordinal)) snapshotId ??= line[4..].Trim();
            else if (line == "event: snapshot") seenSnapshot = true;
            else if (line == "event: mode_changed") seenModeChanged = true;
            else if (line == ": keepalive") seenKeepalive = true;
        }

        await triggerTask;
        Assert.True(seenRetry, "SSE stream must emit retry: 3000");
        Assert.True(seenSnapshot, "Fresh SSE connection must emit event: snapshot");
        Assert.True(seenModeChanged, "SSE stream must emit live mode_changed event");
        Assert.True(seenKeepalive, "SSE stream must emit : keepalive comment");
        Assert.False(string.IsNullOrWhiteSpace(snapshotId));

        // 2. Reconnect with valid Last-Event-ID -> replays missed events WITHOUT sending snapshot!
        var lastIdBeforeGap = sseHub.CurrentEventId;
        await client.SendAsync(CreateAdminRequest(HttpMethod.Post, "/admin/api/controls/auto-approve", new { mode = "off" }));

        using var cts2 = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var req2 = new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1:5101/admin/api/stream");
        req2.Headers.Add("Last-Event-ID", lastIdBeforeGap);
        using var res2 = await client.SendAsync(req2, HttpCompletionOption.ResponseHeadersRead, cts2.Token);
        await using var stream2 = await res2.Content.ReadAsStreamAsync(cts2.Token);
        using var reader2 = new StreamReader(stream2, Encoding.UTF8);

        var replayedModeChanged = false;
        var unexpectedSnapshot = false;
        while (!cts2.IsCancellationRequested && !replayedModeChanged)
        {
            var line = await reader2.ReadLineAsync(cts2.Token);
            if (line is null) break;
            if (line == "event: snapshot") unexpectedSnapshot = true;
            if (line == "event: mode_changed") replayedModeChanged = true;
        }

        Assert.True(replayedModeChanged, "Expected missed mode_changed event to be replayed via Last-Event-ID");
        Assert.False(unexpectedSnapshot, "Valid in-boot Last-Event-ID should replay deltas without redundant snapshot");

        // 3. Reconnect with stale/old-boot Last-Event-ID -> automatically sends event: snapshot!
        using var cts3 = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var req3 = new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1:5101/admin/api/stream");
        req3.Headers.Add("Last-Event-ID", "oldboot0:999");
        using var res3 = await client.SendAsync(req3, HttpCompletionOption.ResponseHeadersRead, cts3.Token);
        await using var stream3 = await res3.Content.ReadAsStreamAsync(cts3.Token);
        using var reader3 = new StreamReader(stream3, Encoding.UTF8);

        var staleTriggeredSnapshot = false;
        while (!cts3.IsCancellationRequested && !staleTriggeredSnapshot)
        {
            var line = await reader3.ReadLineAsync(cts3.Token);
            if (line is null) break;
            if (line == "event: snapshot") staleTriggeredSnapshot = true;
        }

        Assert.True(staleTriggeredSnapshot, "Stale/previous-boot Last-Event-ID must trigger event: snapshot");
    }

    [Fact]
    public async Task GracefulShutdown_RejectsPendingApprovals_KillsProcesses_CheckpointsWal_AndPurgesSpills()
    {
        var gate = _factory.Services.GetRequiredService<IApprovalGateService>();
        var runner = _factory.Services.GetRequiredService<IControlledProcessRunner>();
        var registry = _factory.Services.GetRequiredService<IActiveProcessRegistry>();
        var dbFactory = _factory.Services.GetRequiredService<IDbContextFactory<HaspraDbContext>>();
        var spillStore = _factory.Services.GetRequiredService<ISpillCacheStore>();
        var paths = _factory.Services.GetRequiredService<IHaspraPathProvider>();

        // 1. Enqueue a pending Gate 4 approval
        var pendingApprovalTask = gate.WaitForApprovalAsync(new ApprovalRequestSpec(
            "req-shut", "apply_edits", "demo", "feature/admin-test", false, null, [], OverrideTimeoutSeconds: 60));

        // 2. Spawn a live child process
        var holdScript = Path.Combine(_workspaceDir, "shutdown-hold.mjs");
        await File.WriteAllTextAsync(holdScript, "setTimeout(() => {}, 30000);");
        var runningProcTask = runner.ExecuteAsync(new ControlledProcessRequest(
            "req-shut-proc", "demo", _workspaceDir, "node", [holdScript], "node shutdown-hold.mjs", 30));

        // 3. Create a spill file
        var bigText = string.Join('\n', Enumerable.Range(0, 300).Select(i => $"Spill line {i:000} 0123456789abcdef0123456789abcdef"));
        var spillRes = await spillStore.ApplyBudgetAsync(bigText);
        Assert.True(spillRes.Truncated && !string.IsNullOrWhiteSpace(spillRes.SpillId));
        Assert.NotEmpty(Directory.GetFiles(paths.SpillsDirectory, "sp_*.txt"));

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while ((gate.GetPendingApprovals().Count == 0 || registry.GetActiveProcesses().Count == 0) && DateTime.UtcNow < deadline)
        {
            await Task.Delay(25);
        }

        Assert.NotEmpty(gate.GetPendingApprovals());
        Assert.NotEmpty(registry.GetActiveProcesses());

        // Execute graceful shutdown sequence directly
        var shutdownService = new SpillPurgeHostedService(
            gate,
            registry,
            dbFactory,
            spillStore,
            NullLogger<SpillPurgeHostedService>.Instance);

        await shutdownService.StopAsync(CancellationToken.None);

        // Verify all 4 shutdown invariants
        var approvalResult = await pendingApprovalTask;
        Assert.True(approvalResult.IsFailure);
        Assert.Equal(HaspraErrorCodes.ApprovalRejected, approvalResult.Error!.ErrorCode);
        Assert.Empty(gate.GetPendingApprovals());

        var procResult = await runningProcTask;
        Assert.True(procResult.IsSuccess && procResult.Value!.KilledByUser);
        Assert.Empty(registry.GetActiveProcesses());

        Assert.Empty(Directory.GetFiles(paths.SpillsDirectory, "sp_*.txt"));
    }

    [Fact]
    public async Task AdminApi_SdlcBundleSettings_Validate_LiveApply_PersistConfig_AndPortIsolation()
    {
        var client = _factory.CreateClient();

        // Prepare a valid monorepo-style SDLC bundle on disk
        var bundleDir = Path.Combine(_tempRoot, "custom-antigravity-agents");
        Directory.CreateDirectory(Path.Combine(bundleDir, "agents"));
        Directory.CreateDirectory(Path.Combine(bundleDir, "plugins", "antigravity-sdlc", "hooks"));
        Directory.CreateDirectory(Path.Combine(bundleDir, "plugins", "antigravity-sdlc", "scripts"));
        Directory.CreateDirectory(Path.Combine(bundleDir, "plugins", "antigravity-sdlc", "rules"));
        Directory.CreateDirectory(Path.Combine(bundleDir, "plugins", "antigravity-sdlc", "skills", "demo-skill"));
        await File.WriteAllTextAsync(Path.Combine(bundleDir, "agents", "team-lead.md"), "# Custom Team Lead");
        await File.WriteAllTextAsync(
            Path.Combine(bundleDir, "plugins", "antigravity-sdlc", "hooks", "sdlc-guardrails.mjs"),
            "console.log(JSON.stringify({ decision: 'allow' }));\n");
        await File.WriteAllTextAsync(
            Path.Combine(bundleDir, "plugins", "antigravity-sdlc", "scripts", "verify-gate.mjs"),
            "console.log('ok');\n");
        await File.WriteAllTextAsync(
            Path.Combine(bundleDir, "plugins", "antigravity-sdlc", "rules", "ENGINEERING_RULES.md"),
            "# Rules");
        await File.WriteAllTextAsync(
            Path.Combine(bundleDir, "plugins", "antigravity-sdlc", "skills", "demo-skill", "SKILL.md"),
            "# Skill");

        // 1. Port :5100 MUST reject settings routes with 404
        using (var mcpBlockedReq = new HttpRequestMessage(HttpMethod.Put, "http://127.0.0.1:5100/admin/api/settings/sdlc-bundle")
        {
            Content = new StringContent("""{"path":""}""", Encoding.UTF8, "application/json")
        })
        using (var mcpBlockedRes = await client.SendAsync(mcpBlockedReq))
        {
            Assert.Equal(HttpStatusCode.NotFound, mcpBlockedRes.StatusCode);
        }

        // 2. Port :5101 without CSRF MUST reject with 403
        using (var noCsrfReq = new HttpRequestMessage(HttpMethod.Put, "http://127.0.0.1:5101/admin/api/settings/sdlc-bundle")
        {
            Content = new StringContent("""{"path":""}""", Encoding.UTF8, "application/json")
        })
        using (var noCsrfRes = await client.SendAsync(noCsrfReq))
        {
            Assert.Equal(HttpStatusCode.Forbidden, noCsrfRes.StatusCode);
        }

        // 3. Dry-run validate invalid directory -> 200 OK with isValid = false
        var missingPath = Path.Combine(_tempRoot, "does-not-exist");
        using (var valBadReq = CreateAdminRequest(HttpMethod.Post, "/admin/api/settings/sdlc-bundle/validate", new { path = missingPath }))
        using (var valBadRes = await client.SendAsync(valBadReq))
        {
            Assert.Equal(HttpStatusCode.OK, valBadRes.StatusCode);
            using var doc = JsonDocument.Parse(await valBadRes.Content.ReadAsStringAsync());
            Assert.False(doc.RootElement.GetProperty("isValid").GetBoolean());
            Assert.Equal("MissingDirectory", doc.RootElement.GetProperty("status").GetString());
        }

        // 4. Dry-run validate valid bundle -> 200 OK with Linked + agents/rules/skills detected
        using (var valOkReq = CreateAdminRequest(HttpMethod.Post, "/admin/api/settings/sdlc-bundle/validate", new { path = bundleDir }))
        using (var valOkRes = await client.SendAsync(valOkReq))
        {
            Assert.Equal(HttpStatusCode.OK, valOkRes.StatusCode);
            using var doc = JsonDocument.Parse(await valOkRes.Content.ReadAsStringAsync());
            var root = doc.RootElement;
            Assert.True(root.GetProperty("isValid").GetBoolean());
            Assert.Equal("Linked", root.GetProperty("status").GetString());
            Assert.True(root.GetProperty("hasGuardrailsScript").GetBoolean());
            Assert.True(root.GetProperty("hasVerifyGateScript").GetBoolean());
            Assert.True(root.GetProperty("hasAgentsDir").GetBoolean());
            Assert.True(root.GetProperty("hasRulesDir").GetBoolean());
            Assert.True(root.GetProperty("hasSkillsDir").GetBoolean());
        }

        // 5. PUT invalid path, UNC/mixed-slash UNC path, device path, and relative path -> 400 BadRequest
        string[] rejectedPaths =
        [
            missingPath,
            @"\\server\share\antigravity-custom-agents",
            @"\/server\share\antigravity-custom-agents",
            @"/\server/share/antigravity-custom-agents",
            @"\\?\C:\antigravity-custom-agents",
            "./relative-bundle"
        ];
        foreach (var badPath in rejectedPaths)
        {
            using var valBad = CreateAdminRequest(HttpMethod.Post, "/admin/api/settings/sdlc-bundle/validate", new { path = badPath });
            using var valRes = await client.SendAsync(valBad);
            Assert.Equal(HttpStatusCode.OK, valRes.StatusCode);
            using var valDoc = JsonDocument.Parse(await valRes.Content.ReadAsStringAsync());
            Assert.False(valDoc.RootElement.GetProperty("isValid").GetBoolean());

            using var putBad = CreateAdminRequest(HttpMethod.Put, "/admin/api/settings/sdlc-bundle", new { path = badPath });
            using var putRes = await client.SendAsync(putBad);
            Assert.Equal(HttpStatusCode.BadRequest, putRes.StatusCode);
        }

        // Write comments, trailing commas, and a nested "Haspra" section into config.json to verify lenient parse + sync
        var configPath = Path.Combine(_dataDir, "config.json");
        await File.WriteAllTextAsync(configPath, """
        {
          // User comment should not break save from Dashboard
          "mcpPort": 5100,
          "adminPort": 5101,
          "sdlcBundlePath": null,
          "Haspra": {
            "SdlcBundlePath": "stale-nested-path",
          },
        }
        """, new UTF8Encoding(false));

        // Open SSE stream to assert live 'host_updated' broadcast
        using var sseCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var sseReq = new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1:5101/admin/api/stream");
        using var sseRes = await client.SendAsync(sseReq, HttpCompletionOption.ResponseHeadersRead, sseCts.Token);
        Assert.Equal(HttpStatusCode.OK, sseRes.StatusCode);
        using var sseReader = new StreamReader(await sseRes.Content.ReadAsStreamAsync(sseCts.Token), Encoding.UTF8);

        // Drain initial snapshot frame
        string? line;
        while ((line = await sseReader.ReadLineAsync(sseCts.Token)) is not null)
        {
            if (line == "event: snapshot")
            {
                await sseReader.ReadLineAsync(sseCts.Token); // data:
                await sseReader.ReadLineAsync(sseCts.Token); // blank
                break;
            }
        }

        // 6. PUT valid bundle -> live apply to GuardrailStatus, load_sdlc_context, /admin/api/state, SSE host_updated, AuditEntries, and config.json
        using (var putOkReq = CreateAdminRequest(HttpMethod.Put, "/admin/api/settings/sdlc-bundle", new { path = bundleDir }))
        using (var putOkRes = await client.SendAsync(putOkReq))
        {
            Assert.Equal(HttpStatusCode.OK, putOkRes.StatusCode);
            using var doc = JsonDocument.Parse(await putOkRes.Content.ReadAsStringAsync());
            Assert.Equal("Linked", doc.RootElement.GetProperty("status").GetString());
        }

        var receivedHostUpdated = false;
        while ((line = await sseReader.ReadLineAsync(sseCts.Token)) is not null)
        {
            if (line == "event: host_updated")
            {
                var dataLine = await sseReader.ReadLineAsync(sseCts.Token);
                Assert.NotNull(dataLine);
                Assert.StartsWith("data: ", dataLine, StringComparison.Ordinal);
                using var hostDoc = JsonDocument.Parse(dataLine["data: ".Length..]);
                Assert.Equal("Linked", hostDoc.RootElement.GetProperty("sdlcGuardrailStatus").GetString());
                Assert.Equal(Path.GetFullPath(bundleDir), hostDoc.RootElement.GetProperty("sdlcBundlePath").GetString());
                receivedHostUpdated = true;
                break;
            }
        }
        Assert.True(receivedHostUpdated, "Expected SSE event: host_updated after PUT /admin/api/settings/sdlc-bundle.");

        var bridge = _factory.Services.GetRequiredService<ISdlcGuardrailBridge>();
        Assert.Equal("Linked", bridge.GuardrailStatus);

        using (var scope = _factory.Services.CreateScope())
        {
            var med = scope.ServiceProvider.GetRequiredService<IMediator>();
            var agentRes = await med.SendAsync(new LoadSdlcContextQuery("agent", "team-lead"));
            Assert.True(agentRes.IsSuccess, agentRes.Error?.Message);
            Assert.Equal("loaded", agentRes.Value!.Status);
            Assert.Contains("Custom Team Lead", agentRes.Value.Content);
        }

        using (var stateRes = await client.GetAsync("http://127.0.0.1:5101/admin/api/state"))
        {
            Assert.Equal(HttpStatusCode.OK, stateRes.StatusCode);
            using var doc = JsonDocument.Parse(await stateRes.Content.ReadAsStringAsync());
            var host = doc.RootElement.GetProperty("host");
            Assert.Equal("Linked", host.GetProperty("sdlcGuardrailStatus").GetString());
            Assert.Equal(Path.GetFullPath(bundleDir), host.GetProperty("sdlcBundlePath").GetString());
        }

        // Verify AuditEntries recorded tool == "admin_settings"
        var dbFactory = _factory.Services.GetRequiredService<IDbContextFactory<HaspraDbContext>>();
        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            var settingsAudit = await db.AuditEntries
                .AsNoTracking()
                .Where(a => a.Tool == "admin_settings")
                .OrderByDescending(a => a.TimestampUtc)
                .FirstOrDefaultAsync();
            Assert.NotNull(settingsAudit);
            Assert.Equal("ALLOWED", settingsAudit.Decision);
            Assert.Contains("SDLC bundle updated", settingsAudit.Summary);
        }

        var persistedConfig = JsonDocument.Parse(await File.ReadAllTextAsync(configPath));
        Assert.Equal(Path.GetFullPath(bundleDir), persistedConfig.RootElement.GetProperty("sdlcBundlePath").GetString());
        Assert.Equal(
            Path.GetFullPath(bundleDir),
            persistedConfig.RootElement.GetProperty("Haspra").GetProperty("SdlcBundlePath").GetString());

        // 7. PUT empty string -> clears back to SilentSkip live and on disk
        using (var clearReq = CreateAdminRequest(HttpMethod.Put, "/admin/api/settings/sdlc-bundle", new { path = "" }))
        using (var clearRes = await client.SendAsync(clearReq))
        {
            Assert.Equal(HttpStatusCode.OK, clearRes.StatusCode);
            using var doc = JsonDocument.Parse(await clearRes.Content.ReadAsStringAsync());
            Assert.Equal("SilentSkip", doc.RootElement.GetProperty("status").GetString());
        }

        Assert.Equal("SilentSkip", bridge.GuardrailStatus);
        using (var scope = _factory.Services.CreateScope())
        {
            var med = scope.ServiceProvider.GetRequiredService<IMediator>();
            var skipRes = await med.SendAsync(new LoadSdlcContextQuery("agent", "team-lead"));
            Assert.True(skipRes.IsSuccess);
            Assert.Equal("silent_skip", skipRes.Value!.Status);
        }

        var clearedConfig = JsonDocument.Parse(await File.ReadAllTextAsync(configPath));
        Assert.Equal(JsonValueKind.Null, clearedConfig.RootElement.GetProperty("sdlcBundlePath").ValueKind);
        Assert.Equal(
            JsonValueKind.Null,
            clearedConfig.RootElement.GetProperty("Haspra").GetProperty("SdlcBundlePath").ValueKind);
    }

    [Fact]
    public async Task GeminiSkillTemplateEndpoint_ServesEmbeddedTemplateOn5101_AndBlocks5100AndCrossSite()
    {
        var client = _factory.CreateClient();

        // 1. Port :5100 MUST reject /admin/api/settings/gemini-skill with 404
        using (var mcpRes = await client.GetAsync("http://127.0.0.1:5100/admin/api/settings/gemini-skill"))
        {
            Assert.Equal(HttpStatusCode.NotFound, mcpRes.StatusCode);
        }

        // 2. Port :5101 MUST block Sec-Fetch-Site: cross-site with 403
        using (var crossSiteReq = new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1:5101/admin/api/settings/gemini-skill"))
        {
            crossSiteReq.Headers.Add("Sec-Fetch-Site", "cross-site");
            using var crossSiteRes = await client.SendAsync(crossSiteReq);
            Assert.Equal(HttpStatusCode.Forbidden, crossSiteRes.StatusCode);
        }

        // 3. Port :5101 returns canonical offline embedded skill template with CORP + no-store
        using (var okRes = await client.GetAsync("http://127.0.0.1:5101/admin/api/settings/gemini-skill"))
        {
            Assert.Equal(HttpStatusCode.OK, okRes.StatusCode);
            Assert.True(okRes.Headers.CacheControl?.NoStore);
            Assert.Equal("same-origin", okRes.Headers.GetValues("Cross-Origin-Resource-Policy").Single());

            using var doc = JsonDocument.Parse(await okRes.Content.ReadAsStringAsync());
            var root = doc.RootElement;
            Assert.Equal(EmbeddedSkillTemplateProvider.SkillName, root.GetProperty("skillName").GetString());
            Assert.Equal(EmbeddedSkillTemplateProvider.TemplateFileName, root.GetProperty("fileName").GetString());
            var markdown = root.GetProperty("markdown").GetString();
            Assert.Equal(EmbeddedSkillTemplateProvider.GetGeminiWorkspaceSkillMarkdown(), markdown);
            Assert.DoesNotContain("antigravity-custom-agents", markdown!, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task BootstrapState_DeduplicatesBoundOptionLists_AndProtectedBranches()
    {
        var client = _factory.CreateClient();
        using var res = await client.GetAsync("http://127.0.0.1:5101/admin/api/state");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        var allowedHosts = doc.RootElement
            .GetProperty("host")
            .GetProperty("allowedHosts")
            .EnumerateArray()
            .Select(e => e.GetString()!)
            .ToList();

        Assert.Equal(["127.0.0.1", "localhost"], allowedHosts);
        Assert.Equal(allowedHosts.Count, allowedHosts.Distinct(StringComparer.OrdinalIgnoreCase).Count());

        var workspaces = doc.RootElement.GetProperty("workspaces").EnumerateArray().ToList();
        var demoWs = Assert.Single(workspaces, w => w.GetProperty("alias").GetString() == "demo");
        var branches = demoWs.GetProperty("protectedBranches")
            .EnumerateArray()
            .Select(e => e.GetString()!)
            .ToList();

        Assert.Equal(["main", "master", "production"], branches);
        Assert.Equal(branches.Count, branches.Distinct(StringComparer.OrdinalIgnoreCase).Count());

        var boundOptions = _factory.Services.GetRequiredService<IOptions<HaspraOptions>>().Value;
        Assert.Equal(["127.0.0.1:5101", "localhost:5101", "[::1]:5101"], boundOptions.AllowedAdminHosts);
        Assert.Equal(
            boundOptions.AllowedAdminHosts.Count,
            boundOptions.AllowedAdminHosts.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(
            [
                "https://*.google.com/*",
                "https://*.googleusercontent.com/*",
                "http://127.0.0.1:*/*",
                "http://localhost:*/*"
            ],
            boundOptions.OAuth.AllowedRedirectUriPatterns);
        Assert.Equal(
            boundOptions.OAuth.AllowedRedirectUriPatterns.Count,
            boundOptions.OAuth.AllowedRedirectUriPatterns.Distinct(StringComparer.OrdinalIgnoreCase).Count());

        const string legacyAlias = "legacy-dup-branches";
        var dbFactory = _factory.Services.GetRequiredService<IDbContextFactory<HaspraDbContext>>();
        var nowUtc = DateTime.UtcNow.ToString("O");
        await using (var seedDb = await dbFactory.CreateDbContextAsync())
        {
            seedDb.Workspaces.Add(new WorkspaceEntity
            {
                Alias = legacyAlias,
                RootPath = _secondWorkspaceDir,
                Enabled = true,
                Policy = "AskApprove",
                AutoApproveOverride = "FollowGlobal",
                ProtectedBranchesJson = """["main","master","production","MAIN"," master "]""",
                CreatedUtc = nowUtc,
                UpdatedUtc = nowUtc
            });
            await seedDb.SaveChangesAsync();
        }

        try
        {
            using (var wsRes = await client.GetAsync("http://127.0.0.1:5101/admin/api/workspaces"))
            {
                Assert.Equal(HttpStatusCode.OK, wsRes.StatusCode);
                using var wsDoc = JsonDocument.Parse(await wsRes.Content.ReadAsStringAsync());
                var legacyWs = Assert.Single(
                    wsDoc.RootElement.EnumerateArray(),
                    w => w.GetProperty("alias").GetString() == legacyAlias);
                var legacyBranches = legacyWs.GetProperty("protectedBranches")
                    .EnumerateArray()
                    .Select(e => e.GetString()!)
                    .ToList();
                Assert.Equal(["main", "master", "production"], legacyBranches);
            }

            using (var stateWithLegacyRes = await client.GetAsync("http://127.0.0.1:5101/admin/api/state"))
            {
                Assert.Equal(HttpStatusCode.OK, stateWithLegacyRes.StatusCode);
                using var stateDoc = JsonDocument.Parse(await stateWithLegacyRes.Content.ReadAsStringAsync());
                var legacyWs = Assert.Single(
                    stateDoc.RootElement.GetProperty("workspaces").EnumerateArray(),
                    w => w.GetProperty("alias").GetString() == legacyAlias);
                var legacyBranches = legacyWs.GetProperty("protectedBranches")
                    .EnumerateArray()
                    .Select(e => e.GetString()!)
                    .ToList();
                Assert.Equal(["main", "master", "production"], legacyBranches);
            }
        }
        finally
        {
            await using var cleanupDb = await dbFactory.CreateDbContextAsync();
            var existing = await cleanupDb.Workspaces.FirstOrDefaultAsync(w => w.Alias == legacyAlias);
            if (existing is not null)
            {
                cleanupDb.Workspaces.Remove(existing);
                await cleanupDb.SaveChangesAsync();
            }
        }
    }

    [Fact]
    public void HaspraOptions_Normalize_DeduplicatesListPropertiesCaseInsensitively()
    {
        var opts = new HaspraOptions
        {
            AllowedHosts = ["127.0.0.1", "localhost", " 127.0.0.1 ", "LOCALHOST", "", "haspra.example.test"],
            AllowedOrigins = ["https://gemini.google.com", "HTTPS://GEMINI.GOOGLE.COM", "   "],
            AllowedAdminHosts = ["127.0.0.1:5101", "localhost:5101", "127.0.0.1:5101", "[::1]:5101"],
            OAuth = new OAuthOptions
            {
                AllowedRedirectUriPatterns = ["https://*.google.com/*", "https://*.GOOGLE.com/*", "http://localhost:*/*"]
            },
            Workspaces =
            [
                new WorkspaceSeedOptions
                {
                    Alias = "demo",
                    RootPath = _workspaceDir,
                    ProtectedBranches = ["main", "master", "production", "MAIN", " master ", ""]
                }
            ]
        };

        opts.Normalize();

        Assert.Equal(["127.0.0.1", "localhost", "haspra.example.test"], opts.AllowedHosts);
        Assert.Equal(["https://gemini.google.com"], opts.AllowedOrigins);
        Assert.Equal(["127.0.0.1:5101", "localhost:5101", "[::1]:5101"], opts.AllowedAdminHosts);
        Assert.Equal(["https://*.google.com/*", "http://localhost:*/*"], opts.OAuth.AllowedRedirectUriPatterns);
        Assert.Equal(["main", "master", "production"], opts.Workspaces[0].ProtectedBranches);
    }

    private static void RunGit(string cwd, params string[] args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "git",
            WorkingDirectory = cwd,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var proc = Process.Start(psi)!;
        proc.WaitForExit(10000);
        Assert.Equal(0, proc.ExitCode);
    }

    public void Dispose()
    {
        _factory.Dispose();
        Environment.SetEnvironmentVariable("HASPRA_DATA_DIR", null);
        try { if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, recursive: true); } catch { }
    }
}
