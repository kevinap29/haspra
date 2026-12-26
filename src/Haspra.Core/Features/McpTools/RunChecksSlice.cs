using System.Text;
using FluentValidation;
using Haspra.Core.Common;
using Haspra.Core.Data;
using Haspra.Core.Features.Approvals;
using Haspra.Core.Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Haspra.Core.Features.McpTools;

public sealed record RunChecksCommand(
    string Workspace,
    string? Preset = null,
    IReadOnlyList<string>? PresetFlags = null,
    string? Executable = null,
    IReadOnlyList<string>? Arguments = null,
    string? Cwd = null,
    int? TimeoutSeconds = null,
    Func<int, string, Task>? OnProgressHeartbeat = null)
    : IRequest<Result<RunChecksOutput>>, IMcpToolRequest
{
    public string ToolName => "run_checks";
    public string WorkspaceAlias => Workspace;
    public IReadOnlyList<string> TargetRelativePaths =>
        !string.IsNullOrWhiteSpace(Cwd) && Cwd.Trim() != "." ? [Cwd] : [];
}

public sealed record RunChecksOutput(
    int ExitCode,
    bool TimedOut,
    bool KilledByUser,
    long DurationMs,
    string Stdout,
    string Stderr,
    bool Truncated,
    string? SpillId = null);

public sealed class RunChecksCommandValidator : AbstractValidator<RunChecksCommand>
{
    public RunChecksCommandValidator()
    {
        RuleFor(x => x.Workspace)
            .NotEmpty()
            .WithMessage("Workspace alias is required.");

        RuleFor(x => x)
            .Must(x => !string.IsNullOrWhiteSpace(x.Preset) ^ !string.IsNullOrWhiteSpace(x.Executable))
            .WithMessage("run_checks requires either 'preset' OR 'executable' (mutually exclusive).");

        When(x => x.TimeoutSeconds.HasValue, () =>
        {
            RuleFor(x => x.TimeoutSeconds!.Value)
                .InclusiveBetween(1, 600)
                .WithMessage("TimeoutSeconds must be between 1 and 600.");
        });
    }
}

public sealed class RunChecksHandler(
    IDbContextFactory<HaspraDbContext> dbContextFactory,
    IWorkspacePathGuard pathGuard,
    IGitContextService gitContextService,
    ISdlcGuardrailBridge guardrailBridge,
    IControlledProcessRunner processRunner,
    ISystemControlState controlState,
    ISessionRuleStore sessionRuleStore,
    ILoopBreaker loopBreaker,
    IApprovalGateService approvalGateService,
    IOptions<HaspraOptions> options,
    IHaspraRequestContext requestContext,
    INativeVerifyGateRunner? nativeVerifyGateRunner = null)
    : IRequestHandler<RunChecksCommand, Result<RunChecksOutput>>
{
    public async Task<Result<RunChecksOutput>> HandleAsync(RunChecksCommand request, CancellationToken ct = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var workspace = await db.Workspaces
            .AsNoTracking()
            .FirstOrDefaultAsync(w => w.Alias == request.Workspace, ct)
            .ConfigureAwait(false);

        if (workspace is null)
        {
            return Result<RunChecksOutput>.Failure(
                HaspraErrorCodes.WorkspaceNotFound,
                gate: 2,
                message: $"Workspace '{request.Workspace}' is not registered.");
        }

        // Resolve working directory inside workspace root
        var workingDir = workspace.RootPath;
        if (!string.IsNullOrWhiteSpace(request.Cwd) && request.Cwd.Trim() != ".")
        {
            var cwdCheck = pathGuard.ResolveAndValidatePath(workspace.RootPath, request.Cwd, allowNonExistentTarget: false);
            if (!cwdCheck.IsAllowed)
            {
                return Result<RunChecksOutput>.Failure(cwdCheck.Error!);
            }

            if (!Directory.Exists(cwdCheck.ResolvedFullPath!))
            {
                return Result<RunChecksOutput>.Failure(
                    HaspraErrorCodes.PathNotFound,
                    gate: 2,
                    message: $"Working directory '{request.Cwd}' does not exist.");
            }

            workingDir = cwdCheck.ResolvedFullPath!;
        }

        // Gate 2: Allowlist + Anti-Bypass + SdlcGuardrailBridge (fail-closed)
        var evalRes = await guardrailBridge.EvaluateAndResolveAsync(
            new GuardrailCommandSpec(
                WorkspaceRootPath: workspace.RootPath,
                WorkingDirectory: workingDir,
                Preset: request.Preset,
                PresetFlags: request.PresetFlags,
                Executable: request.Executable,
                Arguments: request.Arguments),
            ct).ConfigureAwait(false);

        if (evalRes.IsFailure)
        {
            return Result<RunChecksOutput>.Failure(evalRes.Error!);
        }

        var eval = evalRes.Value!;
        requestContext.AuditCommand = eval.CommandLineSummary;

        var normalizedActionKey = BuildNormalizedCommandKey(request.Preset, request.PresetFlags, request.Executable, request.Arguments);

        // Gate 3: Auto-downgrade expired Full mode TTL before rate tracking & policy evaluation
        await loopBreaker.EnsureAutoApproveFullNotExpiredAsync(ct).ConfigureAwait(false);

        // Gate 3: Loop Breaker mutation rate check (auto-drops Auto-Approve -> OFF on >10 mutations/60s)
        await loopBreaker.RecordMutationAttemptAsync(
            workspace.Alias,
            "run_checks",
            normalizedActionKey,
            ct).ConfigureAwait(false);

        var isLoopBreakerTriggered = loopBreaker.GetStatus().Triggered;
        var isAlwaysAskWorkspace = string.Equals(workspace.AutoApproveOverride, "AlwaysAsk", StringComparison.OrdinalIgnoreCase);

        // Gate 3 Precedence: Workspace AlwaysAsk > SessionRule > Workspace Safe Override > Global AutoApproveMode (Safe / Full) > Gate 4 Manual
        string decision;
        string decisionReason;

        var matchedRule = isLoopBreakerTriggered || isAlwaysAskWorkspace
            ? null
            : sessionRuleStore.TryMatchRunChecks(
                workspace.Alias,
                request.Preset,
                request.Executable,
                request.Arguments);

        if (matchedRule is not null)
        {
            decision = "SESSION";
            decisionReason = $"Matched session rule '{matchedRule.Pattern}'";
        }
        else
        {
            var effectiveMode = Gate3PolicyEvaluator.ComputeEffectiveAutoApproveMode(
                controlState.AutoApproveMode,
                workspace.AutoApproveOverride);

            var isSafeCommand = Gate3PolicyEvaluator.IsSafeRunChecksCommand(
                request.Preset,
                request.Executable,
                request.Arguments);

            if (effectiveMode == "full")
            {
                decision = "AUTO";
                decisionReason = "Auto-Approve (Full)";
            }
            else if (effectiveMode == "safe" && isSafeCommand)
            {
                decision = "AUTO";
                decisionReason = "Auto-Approve (Safe)";
            }
            else
            {
                // Gate 4: Manual Approval Queue
                var branchInfo = await gitContextService
                    .GetBranchInfoAsync(workspace.RootPath, workspace.GetProtectedBranches(), ct)
                    .ConfigureAwait(false);

                var checkPayload = new CheckApprovalPayloadDto(
                    Preset: request.Preset,
                    Executable: eval.ResolvedExecutable,
                    Arguments: eval.ResolvedArguments,
                    WorkingDir: workingDir,
                    GuardrailStatus: "PASS",
                    GuardrailRulesChecked: eval.RulesChecked);

                var scopeOptions = Gate3PolicyEvaluator.BuildRunChecksScopeOptions(
                    workspace.Alias,
                    request.Preset,
                    request.Executable,
                    request.Arguments,
                    workspace.AutoApproveOverride);

                var approvalSpec = new ApprovalRequestSpec(
                    RequestId: requestContext.RequestId,
                    Tool: "run_checks",
                    Workspace: workspace.Alias,
                    Branch: branchInfo.CurrentBranch ?? "n/a",
                    HighRisk: !isSafeCommand,
                    HighRiskReason: !isSafeCommand ? "High Risk — Manual Only in Safe Mode" : null,
                    SessionScopeOptions: scopeOptions,
                    CheckPayload: checkPayload);

                var gate4Res = await approvalGateService
                    .WaitForApprovalAsync(approvalSpec, request.OnProgressHeartbeat, ct)
                    .ConfigureAwait(false);

                if (gate4Res.IsFailure)
                {
                    if (gate4Res.Error!.ErrorCode == HaspraErrorCodes.ApprovalRejected)
                    {
                        requestContext.AuditRejectReason = gate4Res.Error.Message;
                    }

                    return Result<RunChecksOutput>.Failure(gate4Res.Error);
                }

                var outcome = gate4Res.Value!;
                decision = outcome.Decision == "session" ? "SESSION" : "APPROVED";
                decisionReason = outcome.Decision == "session"
                    ? $"Approved for session ({outcome.SessionScope})"
                    : "Manually approved once";
            }
        }

        // Gate 5: Controlled Process Execution
        // Re-verify Gate 1-2 invariants immediately before execution (closes TOCTOU during Gate 4 wait)
        if (controlState.IsPaused)
        {
            return Result<RunChecksOutput>.Failure(
                HaspraErrorCodes.HaspraPaused,
                gate: 1,
                message: "Haspra is paused by user.");
        }

        await using (var freshDb = await dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false))
        {
            var freshWorkspace = await freshDb.Workspaces
                .AsNoTracking()
                .FirstOrDefaultAsync(w => w.Alias == request.Workspace, ct)
                .ConfigureAwait(false);

            if (freshWorkspace is null)
            {
                return Result<RunChecksOutput>.Failure(
                    HaspraErrorCodes.WorkspaceNotFound,
                    gate: 2,
                    message: $"Workspace '{request.Workspace}' is no longer registered.");
            }

            if (!freshWorkspace.Enabled)
            {
                return Result<RunChecksOutput>.Failure(
                    HaspraErrorCodes.WorkspaceDisabled,
                    gate: 2,
                    message: $"Workspace '{freshWorkspace.Alias}' was disabled before execution.");
            }

            var rootComparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;
            if (!string.Equals(Path.GetFullPath(freshWorkspace.RootPath), Path.GetFullPath(workspace.RootPath), rootComparison))
            {
                return Result<RunChecksOutput>.Failure(
                    HaspraErrorCodes.ConflictModifiedOnDisk,
                    gate: 2,
                    message: $"Workspace '{freshWorkspace.Alias}' root path changed during approval; retry command.",
                    retryable: true);
            }
        }

        Result<ControlledProcessResult> execRes;
        if (eval.UseNativeVerifyGate)
        {
            if (nativeVerifyGateRunner is null)
            {
                return Result<RunChecksOutput>.Failure(
                    HaspraErrorCodes.GuardrailUnavailable,
                    gate: 2,
                    message: "Native verify_gate runner is not registered on this host.");
            }

            var skipSecurity = request.PresetFlags?.Contains("--skip-security", StringComparer.Ordinal) == true;
            var strict = request.PresetFlags?.Contains("--strict", StringComparer.Ordinal) == true;
            execRes = await nativeVerifyGateRunner.ExecuteAsync(
                new NativeVerifyGateRequest(
                    RequestId: requestContext.RequestId,
                    WorkspaceAlias: workspace.Alias,
                    WorkspaceRootPath: workspace.RootPath,
                    SkipSecurity: skipSecurity,
                    Strict: strict,
                    TimeoutSeconds: request.TimeoutSeconds),
                ct).ConfigureAwait(false);
        }
        else
        {
            execRes = await processRunner.ExecuteAsync(
                new ControlledProcessRequest(
                    RequestId: requestContext.RequestId,
                    WorkspaceAlias: workspace.Alias,
                    WorkingDirectory: workingDir,
                    Executable: eval.ResolvedExecutable,
                    Arguments: eval.ResolvedArguments,
                    CommandSummary: eval.CommandLineSummary,
                    TimeoutSeconds: request.TimeoutSeconds),
                ct).ConfigureAwait(false);
        }

        if (execRes.IsFailure)
        {
            return Result<RunChecksOutput>.Failure(execRes.Error!);
        }

        var procResult = execRes.Value!;
        var succeeded = procResult.ExitCode == 0 && !procResult.TimedOut && !procResult.KilledByUser;

        await loopBreaker.RecordActionOutcomeAsync(
            workspace.Alias,
            "run_checks",
            normalizedActionKey,
            succeeded: succeeded,
            commandLabel: eval.CommandLineSummary,
            ct).ConfigureAwait(false);

        var returnedBytes = Encoding.UTF8.GetByteCount(procResult.Stdout) + Encoding.UTF8.GetByteCount(procResult.Stderr);
        requestContext.AuditDecision = decision;
        requestContext.AuditDecisionReason = decisionReason;
        requestContext.AuditSpillId = procResult.SpillId;
        requestContext.AuditRawBytes = Math.Max(procResult.RawBytes, returnedBytes);
        requestContext.AuditOutputBytes = returnedBytes;
        requestContext.AuditOutputCapBytes = options.Value.SpillCache.MaxInlineBytes;
        requestContext.AuditSummary = procResult.KilledByUser
            ? $"run_checks killed by user: {eval.CommandLineSummary}"
            : procResult.TimedOut
                ? $"run_checks timed out: {eval.CommandLineSummary}"
                : $"run_checks exited {procResult.ExitCode}: {eval.CommandLineSummary}";

        return Result<RunChecksOutput>.Success(new RunChecksOutput(
            ExitCode: procResult.ExitCode,
            TimedOut: procResult.TimedOut,
            KilledByUser: procResult.KilledByUser,
            DurationMs: procResult.DurationMs,
            Stdout: procResult.Stdout,
            Stderr: procResult.Stderr,
            Truncated: procResult.Truncated,
            SpillId: procResult.SpillId));
    }

    private static string BuildNormalizedCommandKey(
        string? preset,
        IReadOnlyList<string>? presetFlags,
        string? executable,
        IReadOnlyList<string>? arguments)
    {
        if (!string.IsNullOrWhiteSpace(preset))
        {
            var flags = presetFlags is null || presetFlags.Count == 0
                ? string.Empty
                : " " + string.Join(' ', presetFlags.OrderBy(f => f, StringComparer.Ordinal));
            return $"preset:{preset.Trim().ToLowerInvariant()}{flags}";
        }

        var exe = (executable ?? string.Empty).Trim().ToLowerInvariant();
        var args = arguments is null || arguments.Count == 0 ? string.Empty : " " + string.Join(' ', arguments);
        return $"{exe}{args}";
    }
}
