using FluentValidation;
using Haspra.Core.Common;
using Haspra.Core.Data;
using Haspra.Core.Features.Approvals;
using Haspra.Core.Mediator;
using Microsoft.EntityFrameworkCore;

namespace Haspra.Core.Features.McpTools;

public sealed record ApplyEditsCommand(
    string Workspace,
    bool DryRun,
    IReadOnlyList<EditFileOperationSpec> Edits,
    Func<int, string, Task>? OnProgressHeartbeat = null)
    : IRequest<Result<ApplyEditsOutput>>, IMcpToolRequest
{
    public string ToolName => "apply_edits";
    public string WorkspaceAlias => Workspace;
    public IReadOnlyList<string> TargetRelativePaths =>
        Edits?.Select(e => e.Path).Where(p => !string.IsNullOrWhiteSpace(p)).ToArray() ?? [];
    public bool AllowNonExistentTargets => true;
}

public sealed record ApplyEditsOutput(
    bool Applied,
    bool DryRun,
    string Decision,
    IReadOnlyList<AppliedEditFileResult> Files,
    string? DiffPreview = null);

public sealed class ApplyEditsCommandValidator : AbstractValidator<ApplyEditsCommand>
{
    public ApplyEditsCommandValidator()
    {
        RuleFor(x => x.Workspace)
            .NotEmpty()
            .WithMessage("Workspace alias is required.");

        RuleFor(x => x.Edits)
            .NotNull()
            .Must(e => e is not null && e.Count is >= 1 and <= 50)
            .WithMessage("Edits must contain between 1 and 50 file operations.");

        RuleForEach(x => x.Edits).ChildRules(edit =>
        {
            edit.RuleFor(e => e.Path)
                .NotEmpty()
                .WithMessage("Each edit operation must specify a relative path.");

            edit.RuleFor(e => e.Op)
                .NotEmpty()
                .Must(op => op is not null && op.Trim().ToLowerInvariant() is "edit" or "create" or "overwrite" or "delete")
                .WithMessage("Edit op must be 'edit', 'create', 'overwrite', or 'delete'.");

            edit.When(e => string.Equals(e.Op?.Trim(), "edit", StringComparison.OrdinalIgnoreCase), () =>
            {
                edit.RuleFor(e => e.Hunks)
                    .NotNull()
                    .Must(h => h is not null && h.Count is >= 1 and <= 50)
                    .WithMessage("Edit op 'edit' requires 1..50 hunks.");
            });

            edit.When(
                e => e.Op is not null && e.Op.Trim().ToLowerInvariant() is "create" or "overwrite",
                () =>
                {
                    edit.RuleFor(e => e.Content)
                        .NotNull()
                        .WithMessage("Edit op 'create' and 'overwrite' require non-null content.");
                });
        });
    }
}

public sealed class ApplyEditsHandler(
    IDbContextFactory<HaspraDbContext> dbContextFactory,
    IGitContextService gitContextService,
    IGitIgnoreMatcher gitIgnoreMatcher,
    IAtomicEditEngine atomicEditEngine,
    ISystemControlState controlState,
    ISessionRuleStore sessionRuleStore,
    ILoopBreaker loopBreaker,
    IApprovalGateService approvalGateService,
    IHaspraRequestContext requestContext)
    : IRequestHandler<ApplyEditsCommand, Result<ApplyEditsOutput>>
{
    public async Task<Result<ApplyEditsOutput>> HandleAsync(ApplyEditsCommand request, CancellationToken ct = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var workspace = await db.Workspaces
            .AsNoTracking()
            .FirstOrDefaultAsync(w => w.Alias == request.Workspace, ct)
            .ConfigureAwait(false);

        if (workspace is null)
        {
            return Result<ApplyEditsOutput>.Failure(
                HaspraErrorCodes.WorkspaceNotFound,
                gate: 2,
                message: $"Workspace '{request.Workspace}' is not registered.");
        }

        // Gate 2: Workspace Policy ReadOnly Lock
        if (string.Equals(workspace.Policy, "ReadOnly", StringComparison.OrdinalIgnoreCase))
        {
            return Result<ApplyEditsOutput>.Failure(
                HaspraErrorCodes.WorkspaceReadOnly,
                gate: 2,
                message: $"Workspace '{workspace.Alias}' is configured as ReadOnly; apply_edits is forbidden.");
        }

        // Gate 2: Protected Git Branch Lock
        var protectedBranches = workspace.GetProtectedBranches();
        var branchInfo = await gitContextService
            .GetBranchInfoAsync(workspace.RootPath, protectedBranches, ct)
            .ConfigureAwait(false);

        if (branchInfo.IsOnProtectedBranch)
        {
            return Result<ApplyEditsOutput>.Failure(
                HaspraErrorCodes.ProtectedBranch,
                gate: 2,
                message: $"Mutations are blocked on protected branch '{branchInfo.CurrentBranch}' in workspace '{workspace.Alias}'.");
        }

        var normalizedActionKey = string.Join(
            ';',
            request.Edits
                .Select(e => $"{(e.Op ?? "").Trim().ToLowerInvariant()}:{(e.Path ?? "").Replace('\\', '/').Trim().TrimStart('/')}")
                .OrderBy(s => s, StringComparer.OrdinalIgnoreCase));

        // Atomic in-memory Pre-Check (validates paths, binary detection, preconditions, hunks, BaseFileHash)
        var prepareRes = await atomicEditEngine
            .PrepareAsync(workspace.RootPath, request.Edits, ct)
            .ConfigureAwait(false);

        if (prepareRes.IsFailure)
        {
            if (!request.DryRun)
            {
                await loopBreaker.RecordActionOutcomeAsync(
                    workspace.Alias,
                    "apply_edits",
                    normalizedActionKey,
                    succeeded: false,
                    commandLabel: $"apply_edits ({normalizedActionKey})",
                    ct).ConfigureAwait(false);
            }

            return Result<ApplyEditsOutput>.Failure(prepareRes.Error!);
        }

        var plan = prepareRes.Value!;
        var touchedFiles = plan.Files.Select(f => f.RelativePath).ToArray();
        requestContext.AuditTouchedFiles = touchedFiles;

        // Dry-Run stops cleanly after Gate 1-2 + Pre-Check (no Gate 4, no disk write)
        if (request.DryRun)
        {
            requestContext.AuditDecision = "ALLOWED";
            requestContext.AuditDecisionReason = "Dry-run preview (no disk write)";
            requestContext.AuditSummary = $"apply_edits dry-run preview ({plan.Files.Count} file(s), +{plan.ApprovalPayload.TotalAdditions}/-{plan.ApprovalPayload.TotalDeletions})";

            var previewFiles = plan.Files.Select(f => new AppliedEditFileResult(
                Path: f.RelativePath,
                Op: f.Op,
                Additions: f.Additions,
                Deletions: f.Deletions,
                NewFileHash: null)).ToList();

            return Result<ApplyEditsOutput>.Success(new ApplyEditsOutput(
                Applied: false,
                DryRun: true,
                Decision: "ALLOWED",
                Files: previewFiles,
                DiffPreview: plan.DiffPreview));
        }

        // Gate 3: Auto-downgrade expired Full mode TTL before rate tracking & policy evaluation
        await loopBreaker.EnsureAutoApproveFullNotExpiredAsync(ct).ConfigureAwait(false);

        // Gate 3: Loop Breaker rate tracking (auto-drops Auto-Approve -> OFF on >10 mutations/60s)
        await loopBreaker.RecordMutationAttemptAsync(
            workspace.Alias,
            "apply_edits",
            normalizedActionKey,
            ct).ConfigureAwait(false);

        var containsDelete = plan.Files.Any(f => string.Equals(f.Op, "delete", StringComparison.OrdinalIgnoreCase));
        var containsHighRiskManifest = Gate3PolicyEvaluator.ContainsHighRiskBuildOrManifestFile(touchedFiles);
        var hasAntiSlopDefects = plan.ApprovalPayload.HasAntiSlopDefects;
        var isHighRisk = containsDelete || containsHighRiskManifest || hasAntiSlopDefects;
        var isLoopBreakerTriggered = loopBreaker.GetStatus().Triggered;
        var isAlwaysAskWorkspace = string.Equals(workspace.AutoApproveOverride, "AlwaysAsk", StringComparison.OrdinalIgnoreCase);

        // Gate 3 Precedence: Workspace AlwaysAsk > SessionRule (skipped on Anti-Slop ERROR) > Workspace Safe Override > Global AutoApproveMode (Safe / Full) > Gate 4 Manual
        string decision;
        string decisionReason;

        var matchedRule = isLoopBreakerTriggered || isAlwaysAskWorkspace || hasAntiSlopDefects
            ? null
            : sessionRuleStore.TryMatchApplyEdits(workspace.Alias, touchedFiles, containsDelete);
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

            if (effectiveMode == "full")
            {
                decision = "AUTO";
                decisionReason = hasAntiSlopDefects
                    ? "Auto-Approve (Full — Anti-Slop defect flagged in audit)"
                    : "Auto-Approve (Full)";
            }
            else if (effectiveMode == "safe" && !isHighRisk)
            {
                decision = "AUTO";
                decisionReason = "Auto-Approve (Safe)";
            }
            else
            {
                // Gate 4: Manual Approval Queue
                var scopeOptions = Gate3PolicyEvaluator.BuildApplyEditsScopeOptions(
                    workspace.Alias,
                    plan,
                    workspace.AutoApproveOverride);
                var highRiskTags = new List<string>(3);
                if (containsDelete) highRiskTags.Add("Delete");
                if (containsHighRiskManifest) highRiskTags.Add("Build/Manifest File");
                if (hasAntiSlopDefects) highRiskTags.Add("Anti-Slop Defect");
                var highRiskReason = highRiskTags.Count > 0
                    ? $"High Risk ({string.Join(" + ", highRiskTags)}) — Manual Only in Safe Mode"
                    : null;
                var approvalSpec = new ApprovalRequestSpec(
                    RequestId: requestContext.RequestId,
                    Tool: "apply_edits",
                    Workspace: workspace.Alias,
                    Branch: branchInfo.CurrentBranch ?? "n/a",
                    HighRisk: isHighRisk,
                    HighRiskReason: highRiskReason,
                    SessionScopeOptions: scopeOptions,
                    EditPayload: plan.ApprovalPayload);

                var gate4Res = await approvalGateService
                    .WaitForApprovalAsync(approvalSpec, request.OnProgressHeartbeat, ct)
                    .ConfigureAwait(false);

                if (gate4Res.IsFailure)
                {
                    if (gate4Res.Error!.ErrorCode == HaspraErrorCodes.ApprovalRejected)
                    {
                        requestContext.AuditRejectReason = gate4Res.Error.Message;
                    }

                    return Result<ApplyEditsOutput>.Failure(gate4Res.Error);
                }

                var outcome = gate4Res.Value!;
                decision = outcome.Decision == "session" ? "SESSION" : "APPROVED";
                decisionReason = outcome.Decision == "session"
                    ? $"Approved for session ({outcome.SessionScope})"
                    : "Manually approved once";
            }
        }

        // Gate 5: Per-Workspace Write Lock, TOCTOU BaseFileHash re-check, atomic write + journaled rollback
        // Re-verify Gate 1-2 invariants immediately before commit (closes TOCTOU during Gate 4 wait)
        if (controlState.IsPaused)
        {
            return Result<ApplyEditsOutput>.Failure(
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
                return Result<ApplyEditsOutput>.Failure(
                    HaspraErrorCodes.WorkspaceNotFound,
                    gate: 2,
                    message: $"Workspace '{request.Workspace}' is no longer registered.");
            }

            if (!freshWorkspace.Enabled)
            {
                return Result<ApplyEditsOutput>.Failure(
                    HaspraErrorCodes.WorkspaceDisabled,
                    gate: 2,
                    message: $"Workspace '{freshWorkspace.Alias}' was disabled before commit.");
            }

            if (string.Equals(freshWorkspace.Policy, "ReadOnly", StringComparison.OrdinalIgnoreCase))
            {
                return Result<ApplyEditsOutput>.Failure(
                    HaspraErrorCodes.WorkspaceReadOnly,
                    gate: 2,
                    message: $"Workspace '{freshWorkspace.Alias}' is configured as ReadOnly; apply_edits is forbidden.");
            }

            var rootComparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;
            if (!string.Equals(Path.GetFullPath(freshWorkspace.RootPath), Path.GetFullPath(workspace.RootPath), rootComparison))
            {
                return Result<ApplyEditsOutput>.Failure(
                    HaspraErrorCodes.ConflictModifiedOnDisk,
                    gate: 2,
                    message: $"Workspace '{freshWorkspace.Alias}' root path changed during approval; re-prepare edits.",
                    retryable: true);
            }

            var freshBranchInfo = await gitContextService
                .GetBranchInfoAsync(freshWorkspace.RootPath, freshWorkspace.GetProtectedBranches(), ct)
                .ConfigureAwait(false);
            if (freshBranchInfo.IsOnProtectedBranch)
            {
                return Result<ApplyEditsOutput>.Failure(
                    HaspraErrorCodes.ProtectedBranch,
                    gate: 2,
                    message: $"Mutations are blocked on protected branch '{freshBranchInfo.CurrentBranch}' in workspace '{freshWorkspace.Alias}'.");
            }
        }

        var commitRes = await atomicEditEngine
            .CommitAsync(workspace.Alias, workspace.RootPath, plan, ct)
            .ConfigureAwait(false);

        await loopBreaker.RecordActionOutcomeAsync(
            workspace.Alias,
            "apply_edits",
            normalizedActionKey,
            succeeded: commitRes.IsSuccess,
            commandLabel: $"apply_edits ({normalizedActionKey})",
            ct).ConfigureAwait(false);

        if (commitRes.IsFailure)
        {
            return Result<ApplyEditsOutput>.Failure(commitRes.Error!);
        }

        if (commitRes.Value!.Files.Any(f => string.Equals(Path.GetFileName(f.Path), ".gitignore", StringComparison.OrdinalIgnoreCase)))
        {
            gitIgnoreMatcher.InvalidateCache(workspace.RootPath);
        }

        requestContext.AuditDecision = decision;
        requestContext.AuditDecisionReason = decisionReason;
        requestContext.AuditSummary =
            $"apply_edits committed {commitRes.Value!.Files.Count} file(s) (+{plan.ApprovalPayload.TotalAdditions}/-{plan.ApprovalPayload.TotalDeletions})";

        return Result<ApplyEditsOutput>.Success(new ApplyEditsOutput(
            Applied: true,
            DryRun: false,
            Decision: decision,
            Files: commitRes.Value.Files,
            DiffPreview: null));
    }
}
