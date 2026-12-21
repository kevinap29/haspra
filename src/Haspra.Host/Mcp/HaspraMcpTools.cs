using System.ComponentModel;
using System.Text.Json;
using Haspra.Core.Common;
using Haspra.Core.Features.McpTools;
using Haspra.Core.Mediator;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Haspra.Host.Mcp;

public sealed record BatchSearchQueryArg(
    [property: Description("Query type: 'text', 'regex', or 'glob'.")] string Type,
    [property: Description("Search pattern or glob expression.")] string Pattern,
    [property: Description("Optional relative subdirectory or file path inside the workspace.")] string? Path = null,
    [property: Description("Case-sensitive match (default true).")] bool CaseSensitive = true,
    [property: Description("Context lines around matches (0..10, default 0).")] int ContextLines = 0,
    [property: Description("Maximum results to return (1..100, default 40).")] int MaxResults = 40,
    [property: Description("Output mode: 'content', 'files_with_matches', or 'count' (default 'content').")] string OutputMode = "content");

public sealed record FileSliceArg(
    [property: Description("Relative file path inside the workspace.")] string Path,
    [property: Description("1-based inclusive start line.")] int StartLine,
    [property: Description("1-based inclusive end line.")] int EndLine);

public sealed record EditHunkArg(
    [property: Description("Exact target substring to match in the file (LF-normalized).")] string Target,
    [property: Description("Replacement text.")] string Replacement,
    [property: Description("Optional 1-based inclusive start line for disambiguation.")] int? StartLine = null,
    [property: Description("Optional 1-based inclusive end line for disambiguation.")] int? EndLine = null,
    [property: Description("Replace all occurrences instead of failing on ambiguity (default false).")] bool ReplaceAll = false);

public sealed record EditFileOperationArg(
    [property: Description("Relative file path inside the workspace.")] string Path,
    [property: Description("Operation type: 'edit', 'create', 'overwrite', or 'delete'.")] string Op,
    [property: Description("Full file content (required for 'create' and 'overwrite').")] string? Content = null,
    [property: Description("1..50 exact replacement hunks (required for 'edit').")] IReadOnlyList<EditHunkArg>? Hunks = null);

[McpServerToolType]
public sealed class HaspraMcpTools(
    IMediator mediator,
    IOutputRedactor outputRedactor,
    ILogger<HaspraMcpTools> logger)
{
    internal const string ServerInstructions =
        "Haspra exposes explicitly allowlisted local workspaces under 5-gate security guardrails. " +
        "Workflow guidance: " +
        "(1) Call list_workspaces first to inspect active workspace aliases, policies, and protected branch status; do not call apply_edits when isOnProtectedBranch is true. " +
        "(2) Navigate code within the 8.8 KB UTF-8 budget using batch_search -> quick_outline -> read_slices (paginate oversized outputs with spillId only for needed line ranges). " +
        "(3) Call load_sdlc_context(category: \"catalog\") to check whether the host has linked a local SDLC bundle; if status is \"catalog\", load only the relevant agents, rules, or skills returned by the catalog; if status is \"silent_skip\", follow the workspace's AGENTS.md, README.md, and manifest conventions. " +
        "(4) Apply multi-file edits atomically with apply_edits (use dryRun: true to preview risky or wide refactors) and verify changes with run_checks (or preset \"verify_gate\" when hasVerifyGate is true). " +
        "(5) Never attempt git commit, git push, destructive git commands, or package installs through MCP; provide local commands for the user instead.";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [McpServerTool(Name = "list_workspaces")]
    [Description("List enabled workspaces with policy, autoApproveOverride, current Git branch, and protected branch status.")]
    public Task<CallToolResult> ListWorkspacesAsync(CancellationToken ct = default) =>
        ExecuteToolAsync(
            "list_workspaces",
            () => mediator.SendAsync(new ListWorkspacesQuery(), ct));

    [McpServerTool(Name = "batch_search")]
    [Description("Run 1..20 text, regex, or glob queries across a workspace respecting nested .gitignore and Gate 2 Hard Secret Denylist within an 8.8 KB UTF-8 budget.")]
    public Task<CallToolResult> BatchSearchAsync(
        [Description("Registered workspace alias.")] string workspace,
        [Description("1 to 20 search queries (text, regex, or glob).")] IReadOnlyList<BatchSearchQueryArg> queries,
        CancellationToken ct = default) =>
        ExecuteToolAsync(
            "batch_search",
            () =>
            {
                var mapped = (queries ?? [])
                    .Select(q => new BatchSearchQueryItem(
                        Type: q.Type,
                        Pattern: q.Pattern,
                        Path: q.Path,
                        CaseSensitive: q.CaseSensitive,
                        ContextLines: q.ContextLines,
                        MaxResults: q.MaxResults,
                        OutputMode: q.OutputMode))
                    .ToList();
                return mediator.SendAsync(new BatchSearchQuery(workspace, mapped), ct);
            });

    [McpServerTool(Name = "quick_outline")]
    [Description("Extract lightweight symbol outlines [startLine, endLine] for 1..30 workspace files within an 8.8 KB UTF-8 budget.")]
    public Task<CallToolResult> QuickOutlineAsync(
        [Description("Registered workspace alias.")] string workspace,
        [Description("1 to 30 relative file paths inside the workspace.")] IReadOnlyList<string> paths,
        CancellationToken ct = default) =>
        ExecuteToolAsync(
            "quick_outline",
            () => mediator.SendAsync(new QuickOutlineQuery(workspace, paths ?? []), ct));

    [McpServerTool(Name = "read_slices")]
    [Description("Read specific line ranges from 1..20 workspace files OR paginate an existing spillId within an 8.8 KB UTF-8 budget (slices XOR spillId).")]
    public Task<CallToolResult> ReadSlicesAsync(
        [Description("Registered workspace alias (required when reading file slices).")] string? workspace = null,
        [Description("1 to 20 file line-range slices (mutually exclusive with spillId).")] IReadOnlyList<FileSliceArg>? slices = null,
        [Description("Spill cache ID (sp_YYYYMMDD_xxxxxxxx) to paginate (mutually exclusive with slices).")] string? spillId = null,
        [Description("1-based start line when paginating spillId.")] int? startLine = null,
        [Description("1-based inclusive end line when paginating spillId.")] int? endLine = null,
        CancellationToken ct = default) =>
        ExecuteToolAsync(
            "read_slices",
            () =>
            {
                var mappedSlices = slices?
                    .Select(s => new FileSliceRequest(s.Path, s.StartLine, s.EndLine))
                    .ToList();
                return mediator.SendAsync(new ReadSlicesQuery(workspace, mappedSlices, spillId, startLine, endLine), ct);
            });

    [McpServerTool(Name = "git_status_diff")]
    [Description("Run read-only git status or diff (status, diff_unstaged, diff_staged, diff_stat) on a workspace.")]
    public Task<CallToolResult> GitStatusDiffAsync(
        [Description("Registered workspace alias.")] string workspace,
        [Description("Read-only mode: status, diff_unstaged, diff_staged, or diff_stat (default 'status').")] string mode = "status",
        [Description("Optional relative file or directory path inside the workspace.")] string? path = null,
        CancellationToken ct = default) =>
        ExecuteToolAsync(
            "git_status_diff",
            () => mediator.SendAsync(new GitStatusDiffQuery(workspace, mode, path), ct));

    [McpServerTool(Name = "load_sdlc_context")]
    [Description("Inspect available SDLC artifacts (category='catalog') or load a specific 'agent', 'rule', or 'skill' markdown from configured SdlcBundlePath (returns silent_skip when unset).")]
    public Task<CallToolResult> LoadSdlcContextAsync(
        [Description("SDLC category: 'catalog' (list available artifacts), 'agent', 'rule', or 'skill'.")] string category,
        [Description("Artifact name matching ^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$ (required for 'agent', 'rule', 'skill'; omit for 'catalog').")] string? name = null,
        CancellationToken ct = default) =>
        ExecuteToolAsync(
            "load_sdlc_context",
            () => mediator.SendAsync(new LoadSdlcContextQuery(category, name), ct));

    [McpServerTool(Name = "apply_edits")]
    [Description("Atomically apply 1..50 file edits/creates/overwrites/deletes on a workspace with TOCTOU SHA-256 verification and Gate 3-4 approval (dryRun=true returns preview diff only).")]
    public Task<CallToolResult> ApplyEditsAsync(
        [Description("Registered workspace alias.")] string workspace,
        [Description("1 to 50 file operations (edit, create, overwrite, delete).")] IReadOnlyList<EditFileOperationArg> edits,
        [Description("When true, runs Gate 1-2 and atomic pre-check and returns unified diff preview without writing disk or prompting Gate 4 (default false).")] bool dryRun = false,
        IProgress<ProgressNotificationValue>? progress = null,
        CancellationToken ct = default) =>
        ExecuteToolAsync(
            "apply_edits",
            () =>
            {
                var mapped = (edits ?? [])
                    .Select(e => new EditFileOperationSpec(
                        Path: e.Path,
                        Op: e.Op,
                        Content: e.Content,
                        Hunks: e.Hunks?
                            .Select(h => new EditHunkSpec(
                                Target: h.Target,
                                Replacement: h.Replacement,
                                StartLine: h.StartLine,
                                EndLine: h.EndLine,
                                ReplaceAll: h.ReplaceAll))
                            .ToList()))
                    .ToList();
                return mediator.SendAsync(
                    new ApplyEditsCommand(workspace, dryRun, mapped, CreateProgressCallback(progress)),
                    ct);
            });

    [McpServerTool(Name = "run_checks")]
    [Description("Run an allowlisted verification command (dotnet, npm, node, python, read-only git) or preset 'verify_gate' through SdlcGuardrailBridge, Gate 3-4 approval, and per-process OS guards.")]
    public Task<CallToolResult> RunChecksAsync(
        [Description("Registered workspace alias.")] string workspace,
        [Description("Optional preset ('verify_gate'); mutually exclusive with executable.")] string? preset = null,
        [Description("Optional flags for verify_gate: '--skip-security', '--strict'.")] IReadOnlyList<string>? presetFlags = null,
        [Description("Allowlisted executable: 'dotnet', 'npm', 'node', 'python', or 'git'; mutually exclusive with preset.")] string? executable = null,
        [Description("Direct ArgumentList passed without shell wrapper.")] IReadOnlyList<string>? arguments = null,
        [Description("Optional relative working directory inside the workspace (default '.').")] string? cwd = null,
        [Description("Timeout in seconds (default 120, max 600).")] int? timeoutSeconds = null,
        IProgress<ProgressNotificationValue>? progress = null,
        CancellationToken ct = default) =>
        ExecuteToolAsync(
            "run_checks",
            () => mediator.SendAsync(
                new RunChecksCommand(
                    Workspace: workspace,
                    Preset: preset,
                    PresetFlags: presetFlags,
                    Executable: executable,
                    Arguments: arguments,
                    Cwd: cwd,
                    TimeoutSeconds: timeoutSeconds,
                    OnProgressHeartbeat: CreateProgressCallback(progress)),
                ct));

    private static Func<int, string, Task>? CreateProgressCallback(IProgress<ProgressNotificationValue>? progress)
    {
        if (progress is null) return null;
        return (elapsedSeconds, message) =>
        {
            progress.Report(new ProgressNotificationValue
            {
                Progress = elapsedSeconds,
                Message = message
            });
            return Task.CompletedTask;
        };
    }

    private async Task<CallToolResult> ExecuteToolAsync<T>(
        string toolName,
        Func<Task<Result<T>>> action)
    {
        try
        {
            var result = await action().ConfigureAwait(false);
            return ToCallToolResult(result);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var safeMsg = outputRedactor.Redact(ex.Message);
            logger.LogError(
                "Unhandled {ExceptionType} while executing MCP tool {Tool}: {SafeMessage}",
                ex.GetType().Name,
                toolName,
                safeMsg);
            return ErrorResult(new HaspraError(
                HaspraErrorCodes.InternalError,
                Gate: 5,
                Message: "An unexpected internal error occurred while executing the tool.",
                Retryable: false));
        }
    }

    private static CallToolResult ToCallToolResult<T>(Result<T> result)
    {
        if (result.IsFailure)
        {
            return ErrorResult(result.Error!);
        }

        var json = JsonSerializer.Serialize(result.Value, JsonOptions);
        return new CallToolResult
        {
            IsError = false,
            Content = [new TextContentBlock { Text = json }]
        };
    }

    private static CallToolResult ErrorResult(HaspraError error)
    {
        var payload = JsonSerializer.Serialize(new
        {
            errorCode = error.ErrorCode,
            gate = error.Gate,
            message = error.Message,
            retryable = error.Retryable,
            validationErrors = error.ValidationErrors
        }, JsonOptions);

        return new CallToolResult
        {
            IsError = true,
            Content = [new TextContentBlock { Text = payload }]
        };
    }
}
