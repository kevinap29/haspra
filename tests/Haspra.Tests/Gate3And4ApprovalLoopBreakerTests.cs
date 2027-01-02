using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Haspra.Core;
using Haspra.Core.Common;
using Haspra.Core.Data;
using Haspra.Core.Features.Approvals;
using Haspra.Core.Features.McpTools;
using Haspra.Core.Features.Security;
using Haspra.Core.Features.Workspaces;
using Haspra.Core.Mediator;
using Haspra.Execution;
using Haspra.Security;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Haspra.Tests;

[Collection("HostEnvTests")]
public sealed class Gate3And4ApprovalLoopBreakerTests : IDisposable
{
    private readonly TestWorkspaceFixture _fixture = new();

    private (ServiceProvider Provider, ConcurrentQueue<(string EventName, object Payload)> Events) BuildServicesWithEvents(
        Action<HaspraOptions>? configure = null)
    {
        var events = new ConcurrentQueue<(string, object)>();
        var services = new ServiceCollection();
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Warning));
        services.Configure<HaspraOptions>(opts =>
        {
            opts.SdlcBundlePath = null; // SilentSkip unless explicitly configured by test
            opts.ApprovalTimeoutSeconds = 10;
            opts.Workspaces =
            [
                new WorkspaceSeedOptions
                {
                    Alias = "demo",
                    RootPath = _fixture.WorkspaceDir,
                    Enabled = true,
                    Policy = "AskApprove",
                    AutoApproveOverride = "FollowGlobal",
                    ProtectedBranches = ["main", "master", "production"]
                }
            ];
            configure?.Invoke(opts);
        });

        services.AddHaspraSecurity(overrideDataDir: _fixture.DataDir);
        services.AddHaspraCore();
        services.AddHaspraExecution();
        services.AddSingleton<IHaspraEventBroadcaster>(new CapturingBroadcaster((name, payload) => events.Enqueue((name, payload))));

        var sp = services.BuildServiceProvider();
        return (sp, events);
    }

    [Fact]
    public async Task Precedence_Pause_Gate2_ReadOnly_SessionRule_AlwaysAsk_SafeFull()
    {
        var uiDir = Path.Combine(_fixture.WorkspaceDir, "src", "ui");
        Directory.CreateDirectory(uiDir);
        var filePath = Path.Combine(uiDir, "View.cs");
        await File.WriteAllTextAsync(filePath, "var v = 1;\n", new UTF8Encoding(false));

        var roDir = Path.Combine(_fixture.TempRoot, "ro-ws");
        var askDir = Path.Combine(_fixture.TempRoot, "ask-ws");
        Directory.CreateDirectory(roDir);
        Directory.CreateDirectory(askDir);
        await File.WriteAllTextAsync(Path.Combine(roDir, "a.txt"), "hello\n", new UTF8Encoding(false));
        await File.WriteAllTextAsync(Path.Combine(askDir, "b.txt"), "hello\n", new UTF8Encoding(false));

        var (sp, _) = BuildServicesWithEvents(opts =>
        {
            opts.Workspaces.Add(new WorkspaceSeedOptions
            {
                Alias = "readonly-ws",
                RootPath = roDir,
                Enabled = true,
                Policy = "ReadOnly",
                AutoApproveOverride = "FollowGlobal"
            });
            opts.Workspaces.Add(new WorkspaceSeedOptions
            {
                Alias = "always-ask-ws",
                RootPath = askDir,
                Enabled = true,
                Policy = "AskApprove",
                AutoApproveOverride = "AlwaysAsk"
            });
        });
        using var _ = sp;
        await sp.GetRequiredService<DbFirstSchemaInitializer>().InitializeAsync();

        var controlState = sp.GetRequiredService<ISystemControlState>();
        var sessionStore = sp.GetRequiredService<ISessionRuleStore>();
        var approvalGate = sp.GetRequiredService<IApprovalGateService>();

        // Enable Auto-Approve: Full globally
        controlState.SetAutoApproveMode("full");

        // 1. Pause > everything (Gate 1)
        controlState.SetPaused(true);
        using (var scope = sp.CreateScope())
        {
            var med = scope.ServiceProvider.GetRequiredService<IMediator>();
            var res = await med.SendAsync(new ApplyEditsCommand("demo", false, [new("src/ui/View.cs", "edit", Hunks: [new("v = 1", "v = 2")])]));
            Assert.True(res.IsFailure);
            Assert.Equal(HaspraErrorCodes.HaspraPaused, res.Error!.ErrorCode);
            Assert.Equal(1, res.Error.Gate);
        }
        controlState.SetPaused(false);

        // 2. Gate 2 Secret Denylist > Auto-Approve Full
        using (var scope = sp.CreateScope())
        {
            var med = scope.ServiceProvider.GetRequiredService<IMediator>();
            var res = await med.SendAsync(new ApplyEditsCommand("demo", false, [new(".env", "create", Content: "SECRET=1")]));
            Assert.True(res.IsFailure);
            Assert.Equal(HaspraErrorCodes.SecretDenied, res.Error!.ErrorCode);
            Assert.Equal(2, res.Error.Gate);
        }

        // 3. ReadOnly Workspace > Auto-Approve Full & SessionRule
        await sessionStore.AddRuleAsync("apply_edits", "readonly-ws", "workspace:*", "All");
        using (var scope = sp.CreateScope())
        {
            var med = scope.ServiceProvider.GetRequiredService<IMediator>();
            var res = await med.SendAsync(new ApplyEditsCommand("readonly-ws", false, [new("a.txt", "overwrite", Content: "mutated\n")]));
            Assert.True(res.IsFailure);
            Assert.Equal(HaspraErrorCodes.WorkspaceReadOnly, res.Error!.ErrorCode);
            Assert.Equal(2, res.Error.Gate);
        }

        // 4. AlwaysAsk > Auto-Approve Full (must queue into Gate 4 manual!)
        using (var scope = sp.CreateScope())
        {
            var med = scope.ServiceProvider.GetRequiredService<IMediator>();
            var editTask = med.SendAsync(new ApplyEditsCommand("always-ask-ws", false, [new("b.txt", "overwrite", Content: "manual-1\n")]));

            var card = await WaitForSinglePendingAsync(approvalGate);
            Assert.Equal("apply_edits", card.Tool);
            Assert.Equal("always-ask-ws", card.Workspace);

            var resolveRes = await approvalGate.ResolveAsync(card.Id, "once");
            Assert.True(resolveRes.IsSuccess);

            var editRes = await editTask;
            Assert.True(editRes.IsSuccess, editRes.Error?.Message);
            Assert.Equal("APPROVED", editRes.Value!.Decision);
        }

        // 5. AlwaysAsk > SessionRule (Absolute Lock: pre-existing session rule is ignored & no session scope options offered!)
        await sessionStore.AddRuleAsync("apply_edits", "always-ask-ws", "workspace:*", "Allow workspace");
        using (var scope = sp.CreateScope())
        {
            var med = scope.ServiceProvider.GetRequiredService<IMediator>();
            var editTask = med.SendAsync(new ApplyEditsCommand("always-ask-ws", false, [new("b.txt", "overwrite", Content: "manual-2\n")]));

            var card = await WaitForSinglePendingAsync(approvalGate);
            Assert.Equal("always-ask-ws", card.Workspace);
            Assert.Empty(card.SessionScopeOptions);

            var resolveRes = await approvalGate.ResolveAsync(card.Id, "once");
            Assert.True(resolveRes.IsSuccess);

            var res = await editTask;
            Assert.True(res.IsSuccess, res.Error?.Message);
            Assert.Equal("APPROVED", res.Value!.Decision);
        }

        // 6. Auto-Approve Full auto-approves FollowGlobal workspace
        using (var scope = sp.CreateScope())
        {
            var med = scope.ServiceProvider.GetRequiredService<IMediator>();
            var res = await med.SendAsync(new ApplyEditsCommand("demo", false, [new("src/ui/View.cs", "edit", Hunks: [new("v = 1", "v = 2")])]));
            Assert.True(res.IsSuccess, res.Error?.Message);
            Assert.Equal("AUTO", res.Value!.Decision);
        }
    }

    [Fact]
    public async Task DeleteOp_IsManualOnlyInSafeMode_AndAutoApprovedInFullMode()
    {
        var f1 = Path.Combine(_fixture.WorkspaceDir, "del1.txt");
        var f2 = Path.Combine(_fixture.WorkspaceDir, "del2.txt");
        await File.WriteAllTextAsync(f1, "bye-1\n", new UTF8Encoding(false));
        await File.WriteAllTextAsync(f2, "bye-2\n", new UTF8Encoding(false));

        var (sp, _) = BuildServicesWithEvents();
        using var _ = sp;
        await sp.GetRequiredService<DbFirstSchemaInitializer>().InitializeAsync();

        var controlState = sp.GetRequiredService<ISystemControlState>();
        var approvalGate = sp.GetRequiredService<IApprovalGateService>();

        // In Safe mode: delete MUST go to Gate 4 manual with HighRisk=true and empty SessionScopeOptions
        controlState.SetAutoApproveMode("safe");
        using (var scope = sp.CreateScope())
        {
            var med = scope.ServiceProvider.GetRequiredService<IMediator>();
            var delTask = med.SendAsync(new ApplyEditsCommand("demo", false, [new("del1.txt", "delete")]));

            var card = await WaitForSinglePendingAsync(approvalGate);
            Assert.True(card.HighRisk);
            Assert.Contains("Safe Mode", card.HighRiskReason);
            Assert.Empty(card.SessionScopeOptions);

            // Attempt to Approve for Session on delete must fail validation (card remains pending)
            var badSession = await approvalGate.ResolveAsync(card.Id, "session", "workspace:*");
            Assert.True(badSession.IsFailure);
            Assert.Equal(HaspraErrorCodes.ValidationFailed, badSession.Error!.ErrorCode);

            // Approve once succeeds
            var okOnce = await approvalGate.ResolveAsync(card.Id, "once");
            Assert.True(okOnce.IsSuccess);

            var delRes = await delTask;
            Assert.True(delRes.IsSuccess, delRes.Error?.Message);
            Assert.Equal("APPROVED", delRes.Value!.Decision);
            Assert.False(File.Exists(f1));
        }

        // In Full mode: delete is auto-approved
        controlState.SetAutoApproveMode("full");
        using (var scope = sp.CreateScope())
        {
            var med = scope.ServiceProvider.GetRequiredService<IMediator>();
            var delRes = await med.SendAsync(new ApplyEditsCommand("demo", false, [new("del2.txt", "delete")]));
            Assert.True(delRes.IsSuccess, delRes.Error?.Message);
            Assert.Equal("AUTO", delRes.Value!.Decision);
            Assert.False(File.Exists(f2));
        }
    }

    [Fact]
    public async Task SessionRuleStore_MultiFileAllMatch_AndNeverMatchesDelete()
    {
        var uiDir = Path.Combine(_fixture.WorkspaceDir, "src", "ui");
        var apiDir = Path.Combine(_fixture.WorkspaceDir, "src", "api");
        Directory.CreateDirectory(uiDir);
        Directory.CreateDirectory(apiDir);
        await File.WriteAllTextAsync(Path.Combine(uiDir, "A.cs"), "a=1\n", new UTF8Encoding(false));
        await File.WriteAllTextAsync(Path.Combine(uiDir, "B.cs"), "b=1\n", new UTF8Encoding(false));
        await File.WriteAllTextAsync(Path.Combine(apiDir, "C.cs"), "c=1\n", new UTF8Encoding(false));

        var (sp, _) = BuildServicesWithEvents();
        using var _ = sp;
        await sp.GetRequiredService<DbFirstSchemaInitializer>().InitializeAsync();

        var sessionStore = sp.GetRequiredService<ISessionRuleStore>();
        var approvalGate = sp.GetRequiredService<IApprovalGateService>();

        await sessionStore.AddRuleAsync("apply_edits", "demo", "dir:src/ui/*", "UI edits");

        // 1. Multi-file batch where ALL files are under src/ui/* -> SESSION auto-pass
        using (var scope = sp.CreateScope())
        {
            var med = scope.ServiceProvider.GetRequiredService<IMediator>();
            var res = await med.SendAsync(new ApplyEditsCommand("demo", false,
            [
                new("src/ui/A.cs", "edit", Hunks: [new("a=1", "a=2")]),
                new("src/ui/B.cs", "edit", Hunks: [new("b=1", "b=2")])
            ]));
            Assert.True(res.IsSuccess, res.Error?.Message);
            Assert.Equal("SESSION", res.Value!.Decision);
        }

        // 2. Multi-file batch where 1 file is under src/ui/* and 1 file is under src/api/* -> MUST go to Gate 4!
        using (var scope = sp.CreateScope())
        {
            var med = scope.ServiceProvider.GetRequiredService<IMediator>();
            var mixedTask = med.SendAsync(new ApplyEditsCommand("demo", false,
            [
                new("src/ui/A.cs", "edit", Hunks: [new("a=2", "a=3")]),
                new("src/api/C.cs", "edit", Hunks: [new("c=1", "c=2")])
            ]));

            var card = await WaitForSinglePendingAsync(approvalGate);
            await approvalGate.ResolveAsync(card.Id, "reject", reason: "Keep API untouched");

            var mixedRes = await mixedTask;
            Assert.True(mixedRes.IsFailure);
            Assert.Equal(HaspraErrorCodes.ApprovalRejected, mixedRes.Error!.ErrorCode);
            Assert.Equal("Keep API untouched", mixedRes.Error.Message);
        }

        // 3. Delete under src/ui/* MUST NOT match dir:src/ui/* rule
        Assert.Null(sessionStore.TryMatchApplyEdits("demo", ["src/ui/A.cs"], containsDelete: true));
    }

    [Fact]
    public async Task LoopBreaker_TripsOn11thMutationIn60s_DropsAutoApproveToOff_AuditsAndRoutesToGate4()
    {
        var (sp, events) = BuildServicesWithEvents(opts =>
        {
            opts.LoopBreaker.MaxMutationsPerMinute = 10;
        });
        using var _ = sp;
        await sp.GetRequiredService<DbFirstSchemaInitializer>().InitializeAsync();

        var controlState = sp.GetRequiredService<ISystemControlState>();
        var approvalGate = sp.GetRequiredService<IApprovalGateService>();
        var loopBreaker = sp.GetRequiredService<ILoopBreaker>();

        controlState.SetAutoApproveMode("safe");

        // Mutations 1..10 succeed under Auto-Approve (Safe)
        for (var i = 1; i <= 10; i++)
        {
            using var scope = sp.CreateScope();
            var med = scope.ServiceProvider.GetRequiredService<IMediator>();
            var res = await med.SendAsync(new ApplyEditsCommand("demo", false,
                [new($"file_{i:00}.txt", "create", Content: $"v={i}\n")]));
            Assert.True(res.IsSuccess, res.Error?.Message);
            Assert.Equal("AUTO", res.Value!.Decision);
        }

        Assert.Equal("safe", controlState.AutoApproveMode);
        Assert.False(loopBreaker.GetStatus().Triggered);

        // Mutation 11 within 60s MUST trip LoopBreaker -> Auto-Approve drops to OFF -> routes to Gate 4 manual!
        using (var scope = sp.CreateScope())
        {
            var med = scope.ServiceProvider.GetRequiredService<IMediator>();
            var task11 = med.SendAsync(new ApplyEditsCommand("demo", false,
                [new("file_11.txt", "create", Content: "v=11\n")]));

            var card = await WaitForSinglePendingAsync(approvalGate);
            Assert.Equal("off", controlState.AutoApproveMode);
            Assert.True(loopBreaker.GetStatus().Triggered);
            Assert.Equal(11, loopBreaker.GetStatus().MutationsInWindow);

            // Verify mode_changed SSE emitted & LOOP_BREAKER_TRIPPED persisted to SQLite
            Assert.Contains(events, e => e.EventName == "mode_changed" && e.Payload is SystemModeDto m && m.LoopBreaker.Triggered && m.AutoApproveMode == "off");

            var dbFactory = sp.GetRequiredService<IDbContextFactory<HaspraDbContext>>();
            await using (var db = await dbFactory.CreateDbContextAsync())
            {
                Assert.True(await db.AuditEntries.AnyAsync(a => a.ErrorCode == HaspraErrorCodes.LoopBreakerTripped && a.Gate == 3));
            }

            await approvalGate.ResolveAsync(card.Id, "once");
            var res11 = await task11;
            Assert.True(res11.IsSuccess, res11.Error?.Message);
            Assert.Equal("APPROVED", res11.Value!.Decision);
        }
    }

    [Fact]
    public async Task LoopBreaker_TripsOn3ConsecutiveFailures_RunChecksAndApplyEdits_AndDismissResets()
    {
        var failScript = Path.Combine(_fixture.WorkspaceDir, "fail.mjs");
        await File.WriteAllTextAsync(failScript, "console.error('boom'); process.exit(1);", new UTF8Encoding(false));

        var (sp, _) = BuildServicesWithEvents(opts =>
        {
            opts.LoopBreaker.MaxConsecutiveFailures = 3;
        });
        using var _ = sp;
        await sp.GetRequiredService<DbFirstSchemaInitializer>().InitializeAsync();

        var controlState = sp.GetRequiredService<ISystemControlState>();
        var loopBreaker = sp.GetRequiredService<ILoopBreaker>();
        var approvalGate = sp.GetRequiredService<IApprovalGateService>();

        // Auto-Approve Full so node fail.mjs runs automatically for attempts 1..3
        controlState.SetAutoApproveMode("full");

        for (var i = 1; i <= 3; i++)
        {
            using var scope = sp.CreateScope();
            var med = scope.ServiceProvider.GetRequiredService<IMediator>();
            var res = await med.SendAsync(new RunChecksCommand("demo", Executable: "node", Arguments: [failScript]));
            Assert.True(res.IsSuccess, res.Error?.Message);
            Assert.Equal(1, res.Value!.ExitCode);
        }

        // After 3rd consecutive failure, LoopBreaker tripped & Auto-Approve dropped to OFF
        Assert.Equal("off", controlState.AutoApproveMode);
        Assert.True(loopBreaker.GetStatus().Triggered);
        Assert.Equal(3, loopBreaker.GetStatus().ConsecutiveFailures);

        // 4th attempt MUST go to Gate 4 manual
        using (var scope = sp.CreateScope())
        {
            var med = scope.ServiceProvider.GetRequiredService<IMediator>();
            var t4 = med.SendAsync(new RunChecksCommand("demo", Executable: "node", Arguments: [failScript]));
            var card = await WaitForSinglePendingAsync(approvalGate);
            await approvalGate.ResolveAsync(card.Id, "reject", reason: "Fix script first");
            var r4 = await t4;
            Assert.True(r4.IsFailure);
            Assert.Equal(HaspraErrorCodes.ApprovalRejected, r4.Error!.ErrorCode);
        }

        // DismissLoopBreakerCommand resets triggered & consecutiveFailures
        using (var scope = sp.CreateScope())
        {
            var med = scope.ServiceProvider.GetRequiredService<IMediator>();
            var dismiss = await med.SendAsync(new DismissLoopBreakerCommand());
            Assert.True(dismiss.IsSuccess);
            Assert.False(dismiss.Value!.LoopBreaker.Triggered);
            Assert.Equal(0, dismiss.Value.LoopBreaker.ConsecutiveFailures);
        }
    }

    [Fact]
    public async Task ApprovalGate_TimeoutAutoReject_ClientDisconnect_QueueFull21_AndHeartbeat()
    {
        var (sp, events) = BuildServicesWithEvents(opts =>
        {
            opts.ApprovalTimeoutSeconds = 10;
            opts.MaxPendingApprovals = 20;
            opts.OAuth.MaxPendingOAuthApprovals = 3;
        });
        using var _ = sp;

        var gate = (ApprovalGateService)sp.GetRequiredService<IApprovalGateService>();
        gate.HeartbeatInterval = TimeSpan.FromMilliseconds(150);

        // 1. Timeout fail-closed (APPROVAL_TIMEOUT) + progress heartbeat invoked
        var heartbeats = 0;
        var timeoutSpec = new ApprovalRequestSpec("req-t1", "apply_edits", "demo", "feature/x", false, null, [], OverrideTimeoutSeconds: 1);
        var timeoutRes = await gate.WaitForApprovalAsync(
            timeoutSpec,
            onProgressHeartbeat: (_, _) => { Interlocked.Increment(ref heartbeats); return Task.CompletedTask; });
        Assert.True(timeoutRes.IsFailure);
        Assert.Equal(HaspraErrorCodes.ApprovalTimeout, timeoutRes.Error!.ErrorCode);
        Assert.True(heartbeats >= 1, "Expected at least 1 progress heartbeat before timeout.");
        Assert.Contains(events, e => e.EventName == "approval_heartbeat");
        Assert.Contains(events, e => e.EventName == "approval_resolved");

        // 2. Client disconnect (CLIENT_DISCONNECTED) removes card from queue cleanly
        using var disconnectCts = new CancellationTokenSource();
        var discSpec = new ApprovalRequestSpec("req-d1", "apply_edits", "demo", "feature/x", false, null, [], OverrideTimeoutSeconds: 30);
        var discTask = gate.WaitForApprovalAsync(discSpec, ct: disconnectCts.Token);
        var discCard = await WaitForSinglePendingAsync(gate);
        disconnectCts.Cancel();

        var discRes = await discTask;
        Assert.True(discRes.IsFailure);
        Assert.Equal(HaspraErrorCodes.ClientDisconnected, discRes.Error!.ErrorCode);
        Assert.Empty(gate.GetPendingApprovals());

        // Resolving an already-cancelled ID returns APPROVAL_ALREADY_RESOLVED (409), unknown returns APPROVAL_NOT_FOUND (404)
        var resolveCancelled = await gate.ResolveAsync(discCard.Id, "once");
        Assert.Equal(HaspraErrorCodes.ApprovalAlreadyResolved, resolveCancelled.Error!.ErrorCode);
        var resolveUnknown = await gate.ResolveAsync("ap_doesnotexist", "once");
        Assert.Equal(HaspraErrorCodes.ApprovalNotFound, resolveUnknown.Error!.ErrorCode);

        // 3. Queue cap: 20 pending allowed, 21st rejected with APPROVAL_QUEUE_FULL
        gate.HeartbeatInterval = TimeSpan.FromSeconds(10);
        using var bulkCts = new CancellationTokenSource();
        var pendingTasks = new List<Task<Result<ApprovalDecisionOutcome>>>();
        for (var i = 0; i < 20; i++)
        {
            var s = new ApprovalRequestSpec($"req-q-{i}", "apply_edits", "demo", "feature/x", false, null, [], OverrideTimeoutSeconds: 30);
            pendingTasks.Add(gate.WaitForApprovalAsync(s, ct: bulkCts.Token));
        }

        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (gate.GetPendingApprovals().Count < 20 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(15);
        }
        Assert.Equal(20, gate.GetPendingApprovals().Count);

        var res21 = await gate.WaitForApprovalAsync(
            new ApprovalRequestSpec("req-q-21", "apply_edits", "demo", "feature/x", false, null, [], OverrideTimeoutSeconds: 30));
        Assert.True(res21.IsFailure);
        Assert.Equal(HaspraErrorCodes.ApprovalQueueFull, res21.Error!.ErrorCode);
        Assert.True(res21.Error.Retryable);

        await gate.RejectAllPendingAsync("cleanup");
        await Task.WhenAll(pendingTasks);
        Assert.Empty(gate.GetPendingApprovals());
    }

    [Fact]
    public async Task ProtectedBranchLock_AndDryRunPreview_WorkAsSpecified()
    {
        RunGit(_fixture.WorkspaceDir, "init", "-b", "main");
        RunGit(_fixture.WorkspaceDir, "config", "user.email", "t@haspra.local");
        RunGit(_fixture.WorkspaceDir, "config", "user.name", "Test");
        var f = Path.Combine(_fixture.WorkspaceDir, "hello.txt");
        await File.WriteAllTextAsync(f, "v1\n", new UTF8Encoding(false));
        RunGit(_fixture.WorkspaceDir, "add", "hello.txt");
        RunGit(_fixture.WorkspaceDir, "commit", "-m", "init");

        var (sp, _) = BuildServicesWithEvents();
        using var _ = sp;
        await sp.GetRequiredService<DbFirstSchemaInitializer>().InitializeAsync();

        // On protected branch 'main' -> PROTECTED_BRANCH (Gate 2) even with Auto-Approve Full
        sp.GetRequiredService<ISystemControlState>().SetAutoApproveMode("full");
        using (var scope = sp.CreateScope())
        {
            var med = scope.ServiceProvider.GetRequiredService<IMediator>();
            var blocked = await med.SendAsync(new ApplyEditsCommand("demo", false, [new("hello.txt", "overwrite", Content: "v2\n")]));
            Assert.True(blocked.IsFailure);
            Assert.Equal(HaspraErrorCodes.ProtectedBranch, blocked.Error!.ErrorCode);
            Assert.Equal(2, blocked.Error.Gate);
        }

        // Switch to feature branch and run dryRun: true with Auto-Approve OFF -> succeeds immediately without Gate 4 or disk change
        RunGit(_fixture.WorkspaceDir, "checkout", "-b", "feature/work");
        sp.GetRequiredService<ISystemControlState>().SetAutoApproveMode("off");

        using (var scope = sp.CreateScope())
        {
            var med = scope.ServiceProvider.GetRequiredService<IMediator>();
            var dry = await med.SendAsync(new ApplyEditsCommand("demo", DryRun: true, [new("hello.txt", "overwrite", Content: "v2\n")]));
            Assert.True(dry.IsSuccess, dry.Error?.Message);
            Assert.False(dry.Value!.Applied);
            Assert.True(dry.Value.DryRun);
            Assert.Equal("ALLOWED", dry.Value.Decision);
            Assert.Contains("+v2", dry.Value.DiffPreview);
            Assert.Equal("v1\n", await File.ReadAllTextAsync(f));
        }
    }

    [Fact]
    public async Task McpHttpEndToEnd_ApplyEditsAndRunChecks_WithManualApproval()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "haspra-2b-e2e-" + Guid.NewGuid().ToString("N")[..10]);
        var dataDir = Path.Combine(tempRoot, "data");
        var wsDir = Path.Combine(tempRoot, "ws");
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(wsDir);

        await File.WriteAllTextAsync(Path.Combine(wsDir, "note.txt"), "hello world\n", new UTF8Encoding(false));
        await File.WriteAllTextAsync(Path.Combine(wsDir, "ok.mjs"), "console.log('E2E_RUN_CHECKS_OK');", new UTF8Encoding(false));
        await File.WriteAllTextAsync(
            Path.Combine(wsDir, "package.json"),
            """{"name":"e2e-demo","version":"1.0.0","scripts":{"test":"node ok.mjs"}}""",
            new UTF8Encoding(false));

        var cfg = new HaspraOptions
        {
            SdlcBundlePath = null,
            Workspaces =
            [
                new WorkspaceSeedOptions
                {
                    Alias = "demo",
                    RootPath = wsDir,
                    Enabled = true,
                    Policy = "AskApprove",
                    AutoApproveOverride = "FollowGlobal"
                }
            ]
        };
        await File.WriteAllTextAsync(
            Path.Combine(dataDir, "config.json"),
            JsonSerializer.Serialize(cfg, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));

        Environment.SetEnvironmentVariable("HASPRA_DATA_DIR", dataDir);
        try
        {
            using var factory = new WebApplicationFactory<Program>();
            var client = factory.CreateClient();
            var authSvc = factory.Services.GetRequiredService<BearerTokenAuthService>();
            var pat = BearerTokenAuthService.GenerateToken("haspra_live_", 32);
            await authSvc.RotateStaticTokenForTestingAsync(pat, keepPreviousWithGrace: false);

            var gate = factory.Services.GetRequiredService<IApprovalGateService>();

            // 1. Call apply_edits over POST /mcp (manual approval via Gate 4)
            var editCallTask = CallMcpToolAsync(client, pat, "apply_edits", new
            {
                workspace = "demo",
                dryRun = false,
                edits = new[]
                {
                    new
                    {
                        path = "note.txt",
                        op = "edit",
                        hunks = new[] { new { target = "hello world", replacement = "hello haspra" } }
                    }
                }
            });

            var editCard = await WaitForSinglePendingAsync(gate);
            Assert.Equal("apply_edits", editCard.Tool);
            await gate.ResolveAsync(editCard.Id, "once");

            var (editErr, editText) = await editCallTask;
            Assert.False(editErr, editText);
            Assert.Contains("\"applied\":true", editText);
            Assert.Equal("hello haspra\n", await File.ReadAllTextAsync(Path.Combine(wsDir, "note.txt")));

            // 2. Call safe run_checks (npm test) over POST /mcp (approve for session, then 2nd call passes via SESSION!)
            var checkCall1Task = CallMcpToolAsync(client, pat, "run_checks", new
            {
                workspace = "demo",
                executable = "npm",
                arguments = new[] { "test" }
            });

            var checkCard = await WaitForSinglePendingAsync(gate);
            Assert.Equal("run_checks", checkCard.Tool);
            var resolveSessionRes = await gate.ResolveAsync(checkCard.Id, "session", "cmd:npm test");
            Assert.True(resolveSessionRes.IsSuccess, resolveSessionRes.Error?.Message);

            var (c1Err, c1Text) = await checkCall1Task;
            Assert.False(c1Err, c1Text);
            Assert.Contains("E2E_RUN_CHECKS_OK", c1Text);

            // Second call auto-passes via SessionRule without waiting at Gate 4
            var (c2Err, c2Text) = await CallMcpToolAsync(client, pat, "run_checks", new
            {
                workspace = "demo",
                executable = "npm",
                arguments = new[] { "test" }
            });
            Assert.False(c2Err, c2Text);
            Assert.Contains("E2E_RUN_CHECKS_OK", c2Text);
        }
        finally
        {
            Environment.SetEnvironmentVariable("HASPRA_DATA_DIR", null);
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task LoopBreaker_TripsAndBlocksSessionRuleStore_EvenWhenAutoApproveIsOff()
    {
        var (sp, _) = BuildServicesWithEvents(opts =>
        {
            opts.LoopBreaker.MaxMutationsPerMinute = 10;
        });
        using var _ = sp;
        await sp.GetRequiredService<DbFirstSchemaInitializer>().InitializeAsync();

        var controlState = sp.GetRequiredService<ISystemControlState>();
        var sessionStore = sp.GetRequiredService<ISessionRuleStore>();
        var approvalGate = sp.GetRequiredService<IApprovalGateService>();
        var loopBreaker = sp.GetRequiredService<ILoopBreaker>();

        // AutoApproveMode stays OFF, but a SessionRule is active
        controlState.SetAutoApproveMode("off");
        await sessionStore.AddRuleAsync("apply_edits", "demo", "workspace:*", "Allow all edits");

        // Mutations 1..10 pass via SESSION fast-path
        for (var i = 1; i <= 10; i++)
        {
            using var scope = sp.CreateScope();
            var med = scope.ServiceProvider.GetRequiredService<IMediator>();
            var res = await med.SendAsync(new ApplyEditsCommand("demo", false,
                [new($"sr_file_{i:00}.txt", "create", Content: $"v={i}\n")]));
            Assert.True(res.IsSuccess, res.Error?.Message);
            Assert.Equal("SESSION", res.Value!.Decision);
        }

        Assert.False(loopBreaker.GetStatus().Triggered);

        // Mutation 11 trips LoopBreaker and MUST bypass SessionRule -> routes to Gate 4 manual!
        using (var scope = sp.CreateScope())
        {
            var med = scope.ServiceProvider.GetRequiredService<IMediator>();
            var task11 = med.SendAsync(new ApplyEditsCommand("demo", false,
                [new("sr_file_11.txt", "create", Content: "v=11\n")]));

            var card = await WaitForSinglePendingAsync(approvalGate);
            Assert.True(loopBreaker.GetStatus().Triggered);
            await approvalGate.ResolveAsync(card.Id, "once");
            var res11 = await task11;
            Assert.True(res11.IsSuccess, res11.Error?.Message);
            Assert.Equal("APPROVED", res11.Value!.Decision);
        }

        // After Dismiss, SessionRule fast-path works again
        await loopBreaker.DismissAsync();
        Assert.False(loopBreaker.GetStatus().Triggered);
    }

    [Fact]
    public async Task LoopBreaker_TriggeredWithActiveSessionRule_DoesNotEmitDuplicateAuditOrSseSpam()
    {
        var (sp, events) = BuildServicesWithEvents(opts =>
        {
            opts.LoopBreaker.MaxMutationsPerMinute = 10;
        });
        using var _ = sp;
        await sp.GetRequiredService<DbFirstSchemaInitializer>().InitializeAsync();

        var controlState = sp.GetRequiredService<ISystemControlState>();
        var sessionStore = sp.GetRequiredService<ISessionRuleStore>();
        var approvalGate = sp.GetRequiredService<IApprovalGateService>();
        var loopBreaker = sp.GetRequiredService<ILoopBreaker>();
        var dbFactory = sp.GetRequiredService<IDbContextFactory<HaspraDbContext>>();

        controlState.SetAutoApproveMode("off");
        await sessionStore.AddRuleAsync("apply_edits", "demo", "workspace:*", "Allow all edits");

        // Mutations 1..10 pass via SESSION fast-path
        for (var i = 1; i <= 10; i++)
        {
            using var scope = sp.CreateScope();
            var med = scope.ServiceProvider.GetRequiredService<IMediator>();
            var res = await med.SendAsync(new ApplyEditsCommand("demo", false,
                [new($"nospam_{i:00}.txt", "create", Content: $"v={i}\n")]));
            Assert.True(res.IsSuccess, res.Error?.Message);
            Assert.Equal("SESSION", res.Value!.Decision);
        }

        // Mutations 11, 12, 13 without Dismiss MUST all route to Gate 4 manual,
        // while emitting exactly ONE LOOP_BREAKER_TRIPPED audit entry and ONE mode_changed SSE event.
        for (var i = 11; i <= 13; i++)
        {
            using var scope = sp.CreateScope();
            var med = scope.ServiceProvider.GetRequiredService<IMediator>();
            var task = med.SendAsync(new ApplyEditsCommand("demo", false,
                [new($"nospam_{i:00}.txt", "create", Content: $"v={i}\n")]));

            var card = await WaitForSinglePendingAsync(approvalGate);
            Assert.True(loopBreaker.GetStatus().Triggered);
            await approvalGate.ResolveAsync(card.Id, "once");

            var res = await task;
            Assert.True(res.IsSuccess, res.Error?.Message);
            Assert.Equal("APPROVED", res.Value!.Decision);
        }

        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            var tripAuditCount = await db.AuditEntries.CountAsync(a => a.ErrorCode == HaspraErrorCodes.LoopBreakerTripped);
            Assert.Equal(1, tripAuditCount);
        }

        var modeChangedCount = events.Count(e => e.EventName == "mode_changed");
        Assert.Equal(1, modeChangedCount);
    }

    [Fact]
    public async Task LoopBreaker_ConsecutiveFailuresWithActiveSessionRule_DoesNotEmitDuplicateAuditOrSseSpam()
    {
        var (sp, events) = BuildServicesWithEvents(opts =>
        {
            opts.LoopBreaker.MaxConsecutiveFailures = 3;
            opts.LoopBreaker.MaxMutationsPerMinute = 50;
        });
        using var _ = sp;
        await sp.GetRequiredService<DbFirstSchemaInitializer>().InitializeAsync();

        var controlState = sp.GetRequiredService<ISystemControlState>();
        var sessionStore = sp.GetRequiredService<ISessionRuleStore>();
        var approvalGate = sp.GetRequiredService<IApprovalGateService>();
        var loopBreaker = sp.GetRequiredService<ILoopBreaker>();
        var dbFactory = sp.GetRequiredService<IDbContextFactory<HaspraDbContext>>();

        controlState.SetAutoApproveMode("off");
        await sessionStore.AddRuleAsync("run_checks", "demo", "cmd:dotnet build", "Allow dotnet build");

        // Attempts 1..3 run via SESSION; 3rd failure trips LoopBreaker and clears session rules
        for (var i = 1; i <= 3; i++)
        {
            using var scope = sp.CreateScope();
            var med = scope.ServiceProvider.GetRequiredService<IMediator>();
            var res = await med.SendAsync(new RunChecksCommand("demo", Executable: "dotnet", Arguments: ["build", "missing-nospam.csproj"]));
            Assert.True(res.IsSuccess, res.Error?.Message);
            Assert.NotEqual(0, res.Value!.ExitCode);
        }

        Assert.True(loopBreaker.GetStatus().Triggered);
        Assert.Empty(sessionStore.GetRules());

        // Attempts 4 & 5 without Dismiss MUST route to Gate 4 manual and emit zero extra LOOP_BREAKER_TRIPPED entries
        for (var i = 4; i <= 5; i++)
        {
            using var scope = sp.CreateScope();
            var med = scope.ServiceProvider.GetRequiredService<IMediator>();
            var task = med.SendAsync(new RunChecksCommand("demo", Executable: "dotnet", Arguments: ["build", "missing-nospam.csproj"]));

            var card = await WaitForSinglePendingAsync(approvalGate);
            await approvalGate.ResolveAsync(card.Id, "once");

            var res = await task;
            Assert.True(res.IsSuccess, res.Error?.Message);
            Assert.NotEqual(0, res.Value!.ExitCode);
        }

        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            var tripAuditCount = await db.AuditEntries.CountAsync(a => a.ErrorCode == HaspraErrorCodes.LoopBreakerTripped);
            Assert.Equal(1, tripAuditCount);
        }

        var modeChangedCount = events.Count(e => e.EventName == "mode_changed");
        Assert.Equal(1, modeChangedCount);
    }

    [Fact]
    public async Task ToctouGate4ToGate5_ReVerifiesReadOnly_Disabled_ProtectedBranch_AndPause()
    {
        RunGit(_fixture.WorkspaceDir, "init", "-b", "feature/toctou");
        RunGit(_fixture.WorkspaceDir, "config", "user.email", "t@haspra.local");
        RunGit(_fixture.WorkspaceDir, "config", "user.name", "Test");
        var f = Path.Combine(_fixture.WorkspaceDir, "target.txt");
        await File.WriteAllTextAsync(f, "v1\n", new UTF8Encoding(false));
        RunGit(_fixture.WorkspaceDir, "add", "target.txt");
        RunGit(_fixture.WorkspaceDir, "commit", "-m", "init");

        var (sp, _) = BuildServicesWithEvents();
        using var _ = sp;
        await sp.GetRequiredService<DbFirstSchemaInitializer>().InitializeAsync();

        var gate = sp.GetRequiredService<IApprovalGateService>();
        var dbFactory = sp.GetRequiredService<IDbContextFactory<HaspraDbContext>>();

        // 1. Workspace switched to ReadOnly while waiting in Gate 4 -> WORKSPACE_READONLY on approve
        using (var scope = sp.CreateScope())
        {
            var med = scope.ServiceProvider.GetRequiredService<IMediator>();
            var t = med.SendAsync(new ApplyEditsCommand("demo", false, [new("target.txt", "overwrite", Content: "v2\n")]));
            var card = await WaitForSinglePendingAsync(gate);

            await using (var db = await dbFactory.CreateDbContextAsync())
            {
                var ws = await db.Workspaces.FirstAsync(w => w.Alias == "demo");
                ws.Policy = "ReadOnly";
                await db.SaveChangesAsync();
            }

            await gate.ResolveAsync(card.Id, "once");
            var res = await t;
            Assert.True(res.IsFailure);
            Assert.Equal(HaspraErrorCodes.WorkspaceReadOnly, res.Error!.ErrorCode);
        }

        // Restore AskApprove
        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            var ws = await db.Workspaces.FirstAsync(w => w.Alias == "demo");
            ws.Policy = "AskApprove";
            await db.SaveChangesAsync();
        }

        // 2. Workspace disabled while waiting in Gate 4 -> WORKSPACE_DISABLED on approve
        using (var scope = sp.CreateScope())
        {
            var med = scope.ServiceProvider.GetRequiredService<IMediator>();
            var t = med.SendAsync(new ApplyEditsCommand("demo", false, [new("target.txt", "overwrite", Content: "v2\n")]));
            var card = await WaitForSinglePendingAsync(gate);

            await using (var db = await dbFactory.CreateDbContextAsync())
            {
                var ws = await db.Workspaces.FirstAsync(w => w.Alias == "demo");
                ws.Enabled = false;
                await db.SaveChangesAsync();
            }

            await gate.ResolveAsync(card.Id, "once");
            var res = await t;
            Assert.True(res.IsFailure);
            Assert.Equal(HaspraErrorCodes.WorkspaceDisabled, res.Error!.ErrorCode);
        }

        // Restore Enabled
        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            var ws = await db.Workspaces.FirstAsync(w => w.Alias == "demo");
            ws.Enabled = true;
            await db.SaveChangesAsync();
        }

        // 3. Checkout to protected branch 'main' while waiting in Gate 4 -> PROTECTED_BRANCH on approve
        using (var scope = sp.CreateScope())
        {
            var med = scope.ServiceProvider.GetRequiredService<IMediator>();
            var t = med.SendAsync(new ApplyEditsCommand("demo", false, [new("target.txt", "overwrite", Content: "v2\n")]));
            var card = await WaitForSinglePendingAsync(gate);

            RunGit(_fixture.WorkspaceDir, "checkout", "-b", "main");

            await gate.ResolveAsync(card.Id, "once");
            var res = await t;
            Assert.True(res.IsFailure);
            Assert.Equal(HaspraErrorCodes.ProtectedBranch, res.Error!.ErrorCode);
        }

        Assert.Equal("v1\n", await File.ReadAllTextAsync(f));
    }

    [Fact]
    public async Task SetPausedTrue_RejectsAllPendingApprovalsImmediately()
    {
        var f = Path.Combine(_fixture.WorkspaceDir, "pause-test.txt");
        await File.WriteAllTextAsync(f, "v1\n", new UTF8Encoding(false));

        var (sp, _) = BuildServicesWithEvents();
        using var _ = sp;
        await sp.GetRequiredService<DbFirstSchemaInitializer>().InitializeAsync();

        var gate = sp.GetRequiredService<IApprovalGateService>();

        using var scope = sp.CreateScope();
        var med = scope.ServiceProvider.GetRequiredService<IMediator>();
        var pendingTask = med.SendAsync(new ApplyEditsCommand("demo", false, [new("pause-test.txt", "overwrite", Content: "v2\n")]));
        await WaitForSinglePendingAsync(gate);
        Assert.Single(gate.GetPendingApprovals());

        var pauseRes = await med.SendAsync(new SetPausedCommand(true));
        Assert.True(pauseRes.IsSuccess);
        Assert.True(pauseRes.Value!.IsPaused);
        Assert.Empty(gate.GetPendingApprovals());

        var editRes = await pendingTask;
        Assert.True(editRes.IsFailure);
        Assert.Equal(HaspraErrorCodes.ApprovalRejected, editRes.Error!.ErrorCode);
    }

    [Fact]
    public void Gate3AndSessionRuleStore_ForbidBareCmdExeScopeWithoutSubcommand()
    {
        Assert.Empty(Gate3PolicyEvaluator.BuildRunChecksScopeOptions("demo", null, "node", ["--version"]));
        Assert.Empty(Gate3PolicyEvaluator.BuildRunChecksScopeOptions("demo", null, "python", ["--version"]));
        // High-risk non-safe commands (node, python, dotnet publish) must NOT offer Approve for Session
        Assert.Empty(Gate3PolicyEvaluator.BuildRunChecksScopeOptions("demo", null, "node", ["scripts/check.mjs"]));
        Assert.Empty(Gate3PolicyEvaluator.BuildRunChecksScopeOptions("demo", null, "python", ["script.py"]));
        Assert.Empty(Gate3PolicyEvaluator.BuildRunChecksScopeOptions("demo", null, "dotnet", ["publish"]));
        Assert.Single(Gate3PolicyEvaluator.BuildRunChecksScopeOptions("demo", null, "dotnet", ["test"]));
        Assert.Single(Gate3PolicyEvaluator.BuildRunChecksScopeOptions("demo", "verify_gate", null, null));

        Assert.False(SessionRuleStore.IsValidPattern("run_checks", "cmd:node"));
        Assert.False(SessionRuleStore.IsValidPattern("run_checks", "cmd:python"));
        Assert.False(SessionRuleStore.IsValidPattern("run_checks", "cmd:node --version"));
        Assert.True(SessionRuleStore.IsValidPattern("run_checks", "cmd:verify_gate"));
        Assert.True(SessionRuleStore.IsValidPattern("run_checks", "cmd:node scripts/check.mjs"));
    }

    [Theory]
    [InlineData("src/App/App.csproj", true)]
    [InlineData("src/App/APP.FSPROJ", true)]
    [InlineData("Legacy.vbproj", true)]
    [InlineData("Directory.Build.props", true)]
    [InlineData("build/Custom.TARGETS", true)]
    [InlineData("package.json", true)]
    [InlineData("packages/web/PACKAGE.JSON", true)]
    [InlineData("NuGet.Config", true)]
    [InlineData("global.json", true)]
    [InlineData(".config/dotnet-tools.json", true)]
    [InlineData(".antigravity-sdlc.json", true)]
    [InlineData("sub/.ANTIGRAVITY-SDLC.JSON", true)]
    [InlineData("src/App/Program.cs", false)]
    [InlineData("package-lock.json", false)]
    [InlineData("appsettings.json", false)]
    [InlineData("README.md", false)]
    public void Gate3PolicyEvaluator_IsHighRiskBuildOrManifestFile_MatchesAllBuildAndManifestFiles(
        string relativePath,
        bool expectedHighRisk)
    {
        Assert.Equal(expectedHighRisk, Gate3PolicyEvaluator.IsHighRiskBuildOrManifestFile(relativePath));
    }

    [Fact]
    public async Task HighRiskBuildOrManifestFile_ForcesManualApprovalInSafeMode_NeverMatchesSessionRules_AndAutoInFullMode()
    {
        var srcDir = Path.Combine(_fixture.WorkspaceDir, "src");
        Directory.CreateDirectory(srcDir);
        await File.WriteAllTextAsync(Path.Combine(srcDir, "Normal.cs"), "var x = 1;\n", new UTF8Encoding(false));
        await File.WriteAllTextAsync(Path.Combine(_fixture.WorkspaceDir, "App.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"></Project>\n", new UTF8Encoding(false));
        await File.WriteAllTextAsync(Path.Combine(_fixture.WorkspaceDir, "package.json"), "{\"name\":\"demo\"}\n", new UTF8Encoding(false));
        await File.WriteAllTextAsync(Path.Combine(_fixture.WorkspaceDir, "Directory.Build.props"), "<Project></Project>\n", new UTF8Encoding(false));

        var (sp, _) = BuildServicesWithEvents();
        using var _ = sp;
        await sp.GetRequiredService<DbFirstSchemaInitializer>().InitializeAsync();

        var controlState = sp.GetRequiredService<ISystemControlState>();
        var sessionStore = sp.GetRequiredService<ISessionRuleStore>();
        var approvalGate = sp.GetRequiredService<IApprovalGateService>();

        // Register broad session rules (workspace:* and dir:src/*)
        await sessionStore.AddRuleAsync("apply_edits", "demo", "workspace:*", "Allow workspace");
        await sessionStore.AddRuleAsync("apply_edits", "demo", "dir:src/*", "Allow src");

        // SessionRuleStore MUST NEVER match any high-risk build/manifest file (even with workspace:* or dir:*)
        string[] manifestPaths =
        [
            "App.csproj",
            "src/Sub.fsproj",
            "src/Legacy.vbproj",
            "Directory.Build.props",
            "src/Custom.targets",
            "package.json",
            "nuget.config",
            "global.json",
            ".config/dotnet-tools.json"
        ];
        foreach (var path in manifestPaths)
        {
            Assert.Null(sessionStore.TryMatchApplyEdits("demo", [path], containsDelete: false));
        }
        Assert.Null(sessionStore.TryMatchApplyEdits("demo", ["src/Normal.cs", "App.csproj"], containsDelete: false));
        Assert.NotNull(sessionStore.TryMatchApplyEdits("demo", ["src/Normal.cs"], containsDelete: false));

        // 1. In Safe mode with workspace:* active: editing App.csproj MUST route to Gate 4 manual with HighRisk=true & empty SessionScopeOptions
        controlState.SetAutoApproveMode("safe");
        using (var scope = sp.CreateScope())
        {
            var med = scope.ServiceProvider.GetRequiredService<IMediator>();
            var editTask = med.SendAsync(new ApplyEditsCommand("demo", false,
                [new("App.csproj", "edit", Hunks: [new("Microsoft.NET.Sdk", "Microsoft.NET.Sdk.Web")])]));

            var card = await WaitForSinglePendingAsync(approvalGate);
            Assert.True(card.HighRisk);
            Assert.Equal("High Risk (Build/Manifest File) — Manual Only in Safe Mode", card.HighRiskReason);
            Assert.Empty(card.SessionScopeOptions);

            // Attempt to Approve for Session on manifest file must fail validation
            var badSession = await approvalGate.ResolveAsync(card.Id, "session", "workspace:*");
            Assert.True(badSession.IsFailure);
            Assert.Equal(HaspraErrorCodes.ValidationFailed, badSession.Error!.ErrorCode);

            var okOnce = await approvalGate.ResolveAsync(card.Id, "once");
            Assert.True(okOnce.IsSuccess);

            var res = await editTask;
            Assert.True(res.IsSuccess, res.Error?.Message);
            Assert.Equal("APPROVED", res.Value!.Decision);
        }

        // 2. Combined delete + manifest file reports combined HighRiskReason and empty SessionScopeOptions
        using (var scope = sp.CreateScope())
        {
            var med = scope.ServiceProvider.GetRequiredService<IMediator>();
            var delManifestTask = med.SendAsync(new ApplyEditsCommand("demo", false, [new("package.json", "delete")]));

            var card = await WaitForSinglePendingAsync(approvalGate);
            Assert.True(card.HighRisk);
            Assert.Equal("High Risk (Delete + Build/Manifest File) — Manual Only in Safe Mode", card.HighRiskReason);
            Assert.Empty(card.SessionScopeOptions);

            var okOnce = await approvalGate.ResolveAsync(card.Id, "once");
            Assert.True(okOnce.IsSuccess);

            var res = await delManifestTask;
            Assert.True(res.IsSuccess, res.Error?.Message);
            Assert.Equal("APPROVED", res.Value!.Decision);
        }

        // 3. In Full mode: build/manifest edits are still AUTO (not matched by SessionRule, falls through to Full Auto-Approve)
        controlState.SetAutoApproveMode("full");
        using (var scope = sp.CreateScope())
        {
            var med = scope.ServiceProvider.GetRequiredService<IMediator>();
            var res = await med.SendAsync(new ApplyEditsCommand("demo", false,
                [new("Directory.Build.props", "overwrite", Content: "<Project><PropertyGroup /></Project>\n")]));
            Assert.True(res.IsSuccess, res.Error?.Message);
            Assert.Equal("AUTO", res.Value!.Decision);
        }
    }

    [Fact]
    public async Task Gate3AndSessionRuleStore_NpmRunScriptParity_EnforcesScriptScopedRules()
    {
        Assert.True(Gate3PolicyEvaluator.IsSafeRunChecksCommand(null, "npm", ["run-script", "build"]));
        Assert.False(Gate3PolicyEvaluator.IsSafeRunChecksCommand(null, "npm", ["run-script", "deploy"]));

        var runScriptScopes = Gate3PolicyEvaluator.BuildRunChecksScopeOptions("demo", null, "npm", ["run-script", "build"]);
        Assert.Single(runScriptScopes);
        Assert.Equal("cmd:npm run-script build", runScriptScopes[0].Scope);

        // Missing or flag script argument must NEVER produce bare 'cmd:npm run' or 'cmd:npm run-script'
        Assert.Empty(Gate3PolicyEvaluator.BuildRunChecksScopeOptions("demo", null, "npm", ["run"]));
        Assert.Empty(Gate3PolicyEvaluator.BuildRunChecksScopeOptions("demo", null, "npm", ["run-script"]));
        Assert.Empty(Gate3PolicyEvaluator.BuildRunChecksScopeOptions("demo", null, "npm", ["run", "--silent"]));
        Assert.Empty(Gate3PolicyEvaluator.BuildRunChecksScopeOptions("demo", null, "npm", ["run-script", "--silent"]));

        // SessionRuleStore.IsValidPattern must reject bare npm run / npm run-script or flag 3rd token
        Assert.False(SessionRuleStore.IsValidPattern("run_checks", "cmd:npm run"));
        Assert.False(SessionRuleStore.IsValidPattern("run_checks", "cmd:npm run-script"));
        Assert.False(SessionRuleStore.IsValidPattern("run_checks", "cmd:npm run --silent"));
        Assert.False(SessionRuleStore.IsValidPattern("run_checks", "cmd:npm run-script --silent"));
        Assert.True(SessionRuleStore.IsValidPattern("run_checks", "cmd:npm run build"));
        Assert.True(SessionRuleStore.IsValidPattern("run_checks", "cmd:npm run-script build"));

        var (sp, _) = BuildServicesWithEvents();
        using var _ = sp;
        var sessionStore = sp.GetRequiredService<ISessionRuleStore>();

        await Assert.ThrowsAsync<ArgumentException>(() =>
            sessionStore.AddRuleAsync("run_checks", "demo", "cmd:npm run-script", "Invalid bare run-script"));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            sessionStore.AddRuleAsync("run_checks", "demo", "cmd:npm run", "Invalid bare run"));

        await sessionStore.AddRuleAsync("run_checks", "demo", "cmd:npm run-script build", "Allow npm run-script build");
        Assert.NotNull(sessionStore.TryMatchRunChecks("demo", null, "npm", ["run-script", "build"]));
        Assert.Null(sessionStore.TryMatchRunChecks("demo", null, "npm", ["run-script", "deploy"]));
    }

    [Fact]
    public async Task WorkspaceLifecycle_ClearsStaleSessionRulesOnRootPathChangeAndDelete_AndInvalidatesGitIgnoreCache()
    {
        var altWsDir = Path.Combine(_fixture.TempRoot, "alt-ws");
        Directory.CreateDirectory(altWsDir);
        await File.WriteAllTextAsync(Path.Combine(_fixture.WorkspaceDir, "ignored.log"), "secret-log\n", new UTF8Encoding(false));

        var (sp, _) = BuildServicesWithEvents();
        using var _ = sp;
        await sp.GetRequiredService<DbFirstSchemaInitializer>().InitializeAsync();

        var sessionStore = sp.GetRequiredService<ISessionRuleStore>();
        var gitIgnore = sp.GetRequiredService<IGitIgnoreMatcher>();
        var controlState = sp.GetRequiredService<ISystemControlState>();

        // 1. Editing .gitignore via apply_edits invalidates IGitIgnoreMatcher cache immediately
        Assert.False(gitIgnore.IsIgnored(_fixture.WorkspaceDir, "ignored.log", isDirectory: false));
        controlState.SetAutoApproveMode("safe");
        using (var scope = sp.CreateScope())
        {
            var med = scope.ServiceProvider.GetRequiredService<IMediator>();
            var createGi = await med.SendAsync(new ApplyEditsCommand("demo", false, [new(".gitignore", "create", Content: "*.log\n")]));
            Assert.True(createGi.IsSuccess, createGi.Error?.Message);
        }
        Assert.True(gitIgnore.IsIgnored(_fixture.WorkspaceDir, "ignored.log", isDirectory: false));

        // 2. Updating workspace RootPath clears stale session rules for that workspace
        await sessionStore.AddRuleAsync("apply_edits", "demo", "workspace:*", "All demo edits");
        Assert.Single(sessionStore.GetRules());
        using (var scope = sp.CreateScope())
        {
            var med = scope.ServiceProvider.GetRequiredService<IMediator>();
            var upd = await med.SendAsync(new UpdateWorkspaceCommand("demo", altWsDir, true, "AskApprove", "FollowGlobal"));
            Assert.True(upd.IsSuccess, upd.Error?.Message);
        }
        Assert.Empty(sessionStore.GetRules());

        // 3. Deleting workspace clears stale session rules for that workspace
        await sessionStore.AddRuleAsync("apply_edits", "demo", "workspace:*", "All demo edits again");
        Assert.Single(sessionStore.GetRules());
        using (var scope = sp.CreateScope())
        {
            var med = scope.ServiceProvider.GetRequiredService<IMediator>();
            var del = await med.SendAsync(new DeleteWorkspaceCommand("demo"));
            Assert.True(del.IsSuccess, del.Error?.Message);
        }
        Assert.Empty(sessionStore.GetRules());
    }

    [Fact]
    public async Task AlwaysAsk_AbsoluteLock_BlocksRunChecksSessionRule_EmitsEmptyScopes_AndPurgesOnWorkspaceUpdate()
    {
        var askDir = Path.Combine(_fixture.TempRoot, "ask-lock-ws");
        Directory.CreateDirectory(askDir);
        await File.WriteAllTextAsync(Path.Combine(askDir, "item.txt"), "v1\n", new UTF8Encoding(false));

        var (sp, _) = BuildServicesWithEvents(opts =>
        {
            opts.Workspaces.Add(new WorkspaceSeedOptions
            {
                Alias = "ask-lock",
                RootPath = askDir,
                Enabled = true,
                Policy = "AskApprove",
                AutoApproveOverride = "AlwaysAsk"
            });
        });
        using var _ = sp;
        await sp.GetRequiredService<DbFirstSchemaInitializer>().InitializeAsync();

        var sessionStore = sp.GetRequiredService<ISessionRuleStore>();
        var approvalGate = sp.GetRequiredService<IApprovalGateService>();

        // 1. Pre-existing run_checks SessionRule on AlwaysAsk workspace MUST be ignored and emit empty scopes
        await sessionStore.AddRuleAsync("run_checks", "ask-lock", "cmd:dotnet build", "Allow dotnet build");
        using (var scope = sp.CreateScope())
        {
            var med = scope.ServiceProvider.GetRequiredService<IMediator>();
            var runTask = med.SendAsync(new RunChecksCommand("ask-lock", Executable: "dotnet", Arguments: ["build", "none.csproj"]));
            var card = await WaitForSinglePendingAsync(approvalGate);
            Assert.Equal("run_checks", card.Tool);
            Assert.Empty(card.SessionScopeOptions);
            await approvalGate.ResolveAsync(card.Id, "reject", reason: "test-stop");
            var runRes = await runTask;
            Assert.True(runRes.IsFailure);
        }

        // 2. Updating FollowGlobal workspace 'demo' to AlwaysAsk immediately purges its session rules
        await sessionStore.AddRuleAsync("apply_edits", "demo", "workspace:*", "Allow demo edits");
        Assert.Contains(sessionStore.GetRules(), r => r.Workspace == "demo");
        using (var scope = sp.CreateScope())
        {
            var med = scope.ServiceProvider.GetRequiredService<IMediator>();
            var upd = await med.SendAsync(new UpdateWorkspaceCommand("demo", _fixture.WorkspaceDir, true, "AskApprove", "AlwaysAsk"));
            Assert.True(upd.IsSuccess, upd.Error?.Message);
        }
        Assert.DoesNotContain(sessionStore.GetRules(), r => r.Workspace == "demo");
    }

    [Fact]
    public async Task SessionRuleStore_TryMatchRunChecks_EnforcesSafeCommandParity_AndRejectsHighRiskModifiers()
    {
        var (sp, _) = BuildServicesWithEvents();
        using var _ = sp;
        var sessionStore = sp.GetRequiredService<ISessionRuleStore>();

        await sessionStore.AddRuleAsync("run_checks", "demo", "cmd:dotnet format", "Allow dotnet format");
        await sessionStore.AddRuleAsync("run_checks", "demo", "cmd:npm run build", "Allow npm run build");
        await sessionStore.AddRuleAsync("run_checks", "demo", "cmd:dotnet build", "Allow dotnet build");
        await sessionStore.AddRuleAsync("run_checks", "demo", "cmd:dotnet test", "Allow dotnet test");
        await sessionStore.AddRuleAsync("run_checks", "demo", "cmd:node scripts/check.mjs", "Legacy node rule");

        // Safe variants match
        Assert.NotNull(sessionStore.TryMatchRunChecks("demo", null, "dotnet", ["format", "--verify-no-changes"]));
        Assert.NotNull(sessionStore.TryMatchRunChecks("demo", null, "npm", ["run", "build"]));
        Assert.NotNull(sessionStore.TryMatchRunChecks("demo", null, "dotnet", ["build"]));
        Assert.NotNull(sessionStore.TryMatchRunChecks("demo", null, "dotnet", ["test"]));

        // High-risk modifiers MUST NOT match even with a matching prefix rule
        Assert.Null(sessionStore.TryMatchRunChecks("demo", null, "dotnet", ["format"]));
        Assert.Null(sessionStore.TryMatchRunChecks("demo", null, "npm", ["run", "build", "-w", "other"]));
        Assert.Null(sessionStore.TryMatchRunChecks("demo", null, "npm", ["run", "build", "--workspace=other"]));
        Assert.Null(sessionStore.TryMatchRunChecks("demo", null, "dotnet", ["build", "-p:Configuration=Release"]));
        Assert.Null(sessionStore.TryMatchRunChecks("demo", null, "dotnet", ["test", "--", "extra"]));
        Assert.Null(sessionStore.TryMatchRunChecks("demo", null, "node", ["scripts/check.mjs"]));
    }

    [Fact]
    public async Task SessionRuleStore_AutoExpiresRulesPastTtl_AndBroadcastsUpdate()
    {
        var (sp, events) = BuildServicesWithEvents(opts =>
        {
            opts.SessionRuleTtlMinutes = 15;
        });
        using var _ = sp;

        var store = (SessionRuleStore)sp.GetRequiredService<ISessionRuleStore>();
        var clock = new DateTime(2026, 12, 27, 0, 0, 0, DateTimeKind.Utc);
        store.UtcNowProvider = () => clock;

        var added = await store.AddRuleAsync("apply_edits", "demo", "workspace:*", "Allow edits");
        Assert.Equal(clock.AddMinutes(15).ToString("O"), added.ExpiresUtc);
        Assert.NotNull(store.TryMatchApplyEdits("demo", ["a.txt"], containsDelete: false));

        events.Clear();
        clock = clock.AddMinutes(16);

        Assert.Null(store.TryMatchApplyEdits("demo", ["a.txt"], containsDelete: false));
        Assert.Empty(store.GetRules());
        Assert.Contains(events, e => e.EventName == "session_rules_updated");
    }

    [Fact]
    public async Task LoopBreaker_Trip_ClearsSessionRules_SoDismissDoesNotReactivateStaleRules()
    {
        var (sp, _) = BuildServicesWithEvents(opts =>
        {
            opts.LoopBreaker.MaxMutationsPerMinute = 2;
        });
        using var _ = sp;
        await sp.GetRequiredService<DbFirstSchemaInitializer>().InitializeAsync();

        var sessionStore = sp.GetRequiredService<ISessionRuleStore>();
        var approvalGate = sp.GetRequiredService<IApprovalGateService>();
        var loopBreaker = sp.GetRequiredService<ILoopBreaker>();

        await sessionStore.AddRuleAsync("apply_edits", "demo", "workspace:*", "Allow edits");

        for (var i = 1; i <= 2; i++)
        {
            using var scope = sp.CreateScope();
            var med = scope.ServiceProvider.GetRequiredService<IMediator>();
            var res = await med.SendAsync(new ApplyEditsCommand("demo", false, [new($"lb_clear_{i}.txt", "create", Content: "ok\n")]));
            Assert.True(res.IsSuccess, res.Error?.Message);
            Assert.Equal("SESSION", res.Value!.Decision);
        }

        // 3rd mutation trips LoopBreaker and MUST clear active session rules
        using (var scope = sp.CreateScope())
        {
            var med = scope.ServiceProvider.GetRequiredService<IMediator>();
            var task3 = med.SendAsync(new ApplyEditsCommand("demo", false, [new("lb_clear_3.txt", "create", Content: "ok\n")]));
            var card = await WaitForSinglePendingAsync(approvalGate);
            Assert.True(loopBreaker.GetStatus().Triggered);
            Assert.Empty(sessionStore.GetRules());
            await approvalGate.ResolveAsync(card.Id, "once");
            var res3 = await task3;
            Assert.True(res3.IsSuccess);
        }

        // Dismiss LoopBreaker: stale session rules remain cleared, so 4th mutation MUST still require manual Gate 4!
        await loopBreaker.DismissAsync();
        Assert.Empty(sessionStore.GetRules());
        using (var scope = sp.CreateScope())
        {
            var med = scope.ServiceProvider.GetRequiredService<IMediator>();
            var task4 = med.SendAsync(new ApplyEditsCommand("demo", false, [new("lb_clear_4.txt", "create", Content: "ok\n")]));
            var card4 = await WaitForSinglePendingAsync(approvalGate);
            await approvalGate.ResolveAsync(card4.Id, "once");
            var res4 = await task4;
            Assert.True(res4.IsSuccess);
            Assert.Equal("APPROVED", res4.Value!.Decision);
        }
    }

    [Fact]
    public async Task AutoApproveFullMode_AutoDowngradesToOffAfterTtl_BroadcastsAndAudits()
    {
        var (sp, events) = BuildServicesWithEvents(opts =>
        {
            opts.AutoApproveFullTtlMinutes = 10;
        });
        using var _ = sp;
        await sp.GetRequiredService<DbFirstSchemaInitializer>().InitializeAsync();

        var loopBreaker = (LoopBreaker)sp.GetRequiredService<ILoopBreaker>();
        var controlState = sp.GetRequiredService<ISystemControlState>();
        var approvalGate = sp.GetRequiredService<IApprovalGateService>();
        var dbFactory = sp.GetRequiredService<IDbContextFactory<HaspraDbContext>>();

        var clock = new DateTime(2026, 12, 27, 1, 0, 0, DateTimeKind.Utc);
        loopBreaker.UtcNowProvider = () => clock;

        using (var scope = sp.CreateScope())
        {
            var med = scope.ServiceProvider.GetRequiredService<IMediator>();
            var setRes = await med.SendAsync(new SetAutoApproveCommand("full"));
            Assert.True(setRes.IsSuccess);
            Assert.Equal("full", setRes.Value!.AutoApproveMode);
            Assert.Equal(clock.AddMinutes(10).ToString("O"), setRes.Value.AutoApproveFullExpiresUtc);
        }

        events.Clear();
        clock = clock.AddMinutes(11);

        // Next mutation detects expired Full TTL, downgrades to OFF, audits, broadcasts mode_changed, and routes to Gate 4
        using (var scope = sp.CreateScope())
        {
            var med = scope.ServiceProvider.GetRequiredService<IMediator>();
            var editTask = med.SendAsync(new ApplyEditsCommand("demo", false, [new("full_ttl.txt", "create", Content: "after-ttl\n")]));
            var card = await WaitForSinglePendingAsync(approvalGate);
            Assert.Equal("off", controlState.AutoApproveMode);
            Assert.Null(controlState.AutoApproveFullExpiresUtc);
            await approvalGate.ResolveAsync(card.Id, "once");
            var editRes = await editTask;
            Assert.True(editRes.IsSuccess);
            Assert.Equal("APPROVED", editRes.Value!.Decision);
        }

        Assert.Contains(events, e => e.EventName == "mode_changed");
        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            var settingsAudits = await db.AuditEntries
                .Where(a => a.Tool == "admin_settings")
                .Select(a => a.Summary)
                .ToListAsync();
            Assert.Contains(settingsAudits, s => s.Contains("Auto-Approve (Full) TTL expired", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task ApplyEditsHandler_PreDiskAntiSlopDefects_DowngradesSafeBypassesSessionRuleAndFlagsFullAudit()
    {
        var srcDir = Path.Combine(_fixture.WorkspaceDir, "src");
        Directory.CreateDirectory(srcDir);
        await File.WriteAllTextAsync(Path.Combine(srcDir, "Demo.cs"), "public class Demo { }\n", new UTF8Encoding(false));
        await File.WriteAllTextAsync(Path.Combine(srcDir, "cast.ts"), "export const v = 1;\n", new UTF8Encoding(false));

        var (sp, _) = BuildServicesWithEvents();
        using var _ = sp;
        await sp.GetRequiredService<DbFirstSchemaInitializer>().InitializeAsync();

        var controlState = sp.GetRequiredService<ISystemControlState>();
        var sessionStore = sp.GetRequiredService<ISessionRuleStore>();
        var approvalGate = sp.GetRequiredService<IApprovalGateService>();
        var dbFactory = sp.GetRequiredService<IDbContextFactory<HaspraDbContext>>();

        await sessionStore.AddRuleAsync("apply_edits", "demo", "workspace:*", "Allow workspace");
        controlState.SetAutoApproveMode("safe");

        // 1. Objective ERROR defect in Safe mode with workspace:* SessionRule MUST bypass SessionRule & require manual Gate 4
        using (var scope = sp.CreateScope())
        {
            var med = scope.ServiceProvider.GetRequiredService<IMediator>();
            var editTask = med.SendAsync(new ApplyEditsCommand(
                "demo",
                false,
                [new("src/Demo.cs", "overwrite", Content: "public class Demo\n{\n    // ... existing code ...\n}\n")]));

            var card = await WaitForSinglePendingAsync(approvalGate);
            Assert.True(card.HighRisk);
            Assert.Equal("High Risk (Anti-Slop Defect) \u2014 Manual Only in Safe Mode", card.HighRiskReason);
            Assert.Empty(card.SessionScopeOptions);
            Assert.NotNull(card.EditPayload);
            Assert.True(card.EditPayload!.HasAntiSlopDefects);
            Assert.NotNull(card.EditPayload.AntiSlopFindings);
            Assert.Contains(card.EditPayload.AntiSlopFindings!, f => f.Severity == "ERROR" && f.Rule == "truncation-placeholder");

            var badSession = await approvalGate.ResolveAsync(card.Id, "session", "workspace:*");
            Assert.True(badSession.IsFailure);
            Assert.Equal(HaspraErrorCodes.ValidationFailed, badSession.Error!.ErrorCode);

            var okOnce = await approvalGate.ResolveAsync(card.Id, "once");
            Assert.True(okOnce.IsSuccess);

            var res = await editTask;
            Assert.True(res.IsSuccess, res.Error?.Message);
            Assert.Equal("APPROVED", res.Value!.Decision);
        }

        // 2. Advisory-only WARNING (unsafe-ts-cast) MUST NOT downgrade Safe mode
        await sessionStore.ClearAllAsync();
        using (var scope = sp.CreateScope())
        {
            var med = scope.ServiceProvider.GetRequiredService<IMediator>();
            var res = await med.SendAsync(new ApplyEditsCommand(
                "demo",
                false,
                [new("src/cast.ts", "overwrite", Content: "export const v = (1 as unknown as string);\n")]));

            Assert.True(res.IsSuccess, res.Error?.Message);
            Assert.Equal("AUTO", res.Value!.Decision);
        }

        // 3. Objective ERROR defect in Full mode stays AUTO but flags DecisionReason in SQLite audit log
        controlState.SetAutoApproveMode("full");
        using (var scope = sp.CreateScope())
        {
            var med = scope.ServiceProvider.GetRequiredService<IMediator>();
            var res = await med.SendAsync(new ApplyEditsCommand(
                "demo",
                false,
                [new("src/Demo.cs", "overwrite", Content: "public class Demo\n{\n    // ... remaining implementation ...\n}\n")]));

            Assert.True(res.IsSuccess, res.Error?.Message);
            Assert.Equal("AUTO", res.Value!.Decision);
        }

        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            var auditDetails = await db.AuditEntries
                .Where(a => a.Tool == "apply_edits" && a.Decision == "AUTO")
                .Select(a => a.DetailsJson)
                .ToListAsync();
            Assert.Contains(
                auditDetails,
                d => d is not null && d.Contains("Auto-Approve (Full \\u2014 Anti-Slop defect flagged in audit)", StringComparison.Ordinal)
                     || (d is not null && d.Contains("Auto-Approve (Full \u2014 Anti-Slop defect flagged in audit)", StringComparison.Ordinal)));
        }
    }

    private static async Task<PendingApprovalDto> WaitForSinglePendingAsync(IApprovalGateService gate)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            var pending = gate.GetPendingApprovals();
            if (pending.Count > 0)
            {
                return pending[0];
            }

            await Task.Delay(20);
        }

        throw new TimeoutException("Timed out waiting for pending approval card in ApprovalGateService.");
    }

    private static async Task<(bool IsError, string Text)> CallMcpToolAsync(
        HttpClient client, string bearerToken, string toolName, object arguments)
    {
        var rpcPayload = JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            id = Guid.NewGuid().ToString("N")[..8],
            method = "tools/call",
            @params = new { name = toolName, arguments }
        });

        using var req = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:5100/mcp")
        {
            Content = new StringContent(rpcPayload, Encoding.UTF8, "application/json")
        };
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);

        using var res = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        var body = await res.Content.ReadAsStringAsync();
        string json = body;
        if (body.StartsWith("data:", StringComparison.Ordinal) || body.Contains("\ndata:", StringComparison.Ordinal))
        {
            foreach (var rawLine in body.Split('\n'))
            {
                var line = rawLine.TrimEnd('\r');
                if (line.StartsWith("data:", StringComparison.Ordinal))
                {
                    var candidate = line["data:".Length..].Trim();
                    if (!string.IsNullOrEmpty(candidate)) { json = candidate; break; }
                }
            }
        }

        using var doc = JsonDocument.Parse(json);
        var result = doc.RootElement.GetProperty("result");
        var isError = result.TryGetProperty("isError", out var errEl) && errEl.ValueKind == JsonValueKind.True;
        var text = result.GetProperty("content")[0].GetProperty("text").GetString() ?? string.Empty;
        return (isError, text);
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

    public void Dispose() => _fixture.Dispose();

    private sealed class CapturingBroadcaster(Action<string, object> onEvent) : IHaspraEventBroadcaster
    {
        public Task PublishAsync(string eventName, object payload, CancellationToken ct = default)
        {
            onEvent(eventName, payload);
            return Task.CompletedTask;
        }
    }
}
