using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Haspra.Core.Common;
using Haspra.Core.Features.McpTools;
using Haspra.Core.Mediator;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Haspra.Host.Mcp;

public sealed record BatchSearchQueryArg(
    [property: AllowedValues("text", "regex", "glob")]
    [property: Description("Query type: 'text', 'regex', or 'glob'.")] string Type,
    [property: MinLength(1), MaxLength(2000)]
    [property: Description("Search pattern or glob expression.")] string Pattern,
    [property: Description("Optional relative subdirectory or file path inside the workspace.")] string? Path = null,
    [property: Description("Case-sensitive match (default true).")] bool CaseSensitive = true,
    [property: Range(0, 10)]
    [property: Description("Context lines around matches (0..10, default 0).")] int ContextLines = 0,
    [property: Range(1, 100)]
    [property: Description("Maximum results to return (1..100, default 40).")] int MaxResults = 40,
    [property: AllowedValues("content", "files_with_matches", "count")]
    [property: Description("Output mode: 'content', 'files_with_matches', or 'count' (default 'content').")] string OutputMode = "content");

public sealed record FileSliceArg(
    [property: MinLength(1)]
    [property: Description("Relative file path inside the workspace.")] string Path,
    [property: Range(1, int.MaxValue)]
    [property: Description("1-based inclusive start line.")] int StartLine,
    [property: Range(1, int.MaxValue)]
    [property: Description("1-based inclusive end line.")] int EndLine);

public sealed record EditHunkArg(
    [property: MinLength(1)]
    [property: Description("Exact target substring to match in the file (LF-normalized).")] string Target,
    [property: Description("Replacement text.")] string Replacement,
    [property: Range(1, int.MaxValue)]
    [property: Description("Optional 1-based inclusive start line for disambiguation.")] int? StartLine = null,
    [property: Range(1, int.MaxValue)]
    [property: Description("Optional 1-based inclusive end line for disambiguation.")] int? EndLine = null,
    [property: Description("Replace all occurrences instead of failing on ambiguity (default false).")] bool ReplaceAll = false);

public sealed record EditFileOperationArg(
    [property: MinLength(1)]
    [property: Description("Relative file path inside the workspace.")] string Path,
    [property: AllowedValues("edit", "create", "overwrite", "delete")]
    [property: Description("Operation type: 'edit', 'create', 'overwrite', or 'delete'.")] string Op,
    [property: Description("Full file content (required for 'create' and 'overwrite').")] string? Content = null,
    [property: MinLength(1), MaxLength(50)]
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
        "(3) Call load_sdlc_context(category: \"catalog\") to inspect active SDLC artifacts (custom SdlcBundlePath or built-in embedded pack); if status is \"catalog\", load only the relevant agents, rules, or skills (using skillTriggers when present); if status is \"silent_skip\", follow the workspace's AGENTS.md, README.md, and manifest conventions. " +
        "(4) Apply multi-file edits atomically with apply_edits (use dryRun: true to preview risky or wide refactors) and verify changes with run_checks (or preset \"verify_gate\" when hasVerifyGate is true). " +
        "(5) Never attempt git commit, git push, destructive git commands, or package installs through MCP; provide local commands for the user instead.";

    private static readonly JsonSerializerOptions JsonOptions = CreateReadOnlyJsonOptions();

    internal static JsonSerializerOptions CreateMutableJsonOptions() =>
        new(JsonSerializerDefaults.Web)
        {
            TypeInfoResolver = new DefaultJsonTypeInfoResolver()
        };

    private static JsonSerializerOptions CreateReadOnlyJsonOptions()
    {
        var opts = CreateMutableJsonOptions();
        opts.MakeReadOnly();
        return opts;
    }

    [McpServerTool(
        Name = "list_workspaces",
        Title = "List Allowlisted Workspaces",
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        OpenWorld = false,
        UseStructuredContent = true,
        OutputSchemaType = typeof(ListWorkspacesOutput))]
    [Description(
        "Read-only workspace inventory with no side effects. Lists enabled local workspaces with logical alias, policy ('AskApprove' or 'ReadOnly'), autoApproveOverride, current Git branch, and isOnProtectedBranch flag. " +
        "Returns JSON { workspaces: [{ alias, policy, autoApproveOverride, currentBranch, isOnProtectedBranch }] } (never exposes host filesystem paths; errors return { errorCode, gate, message, retryable } with IsError=true).")]
    public Task<CallToolResult> ListWorkspacesAsync(CancellationToken ct = default) =>
        ExecuteToolAsync(
            "list_workspaces",
            () => mediator.SendAsync(new ListWorkspacesQuery(), ct));

    [McpServerTool(
        Name = "batch_search",
        Title = "Batch Workspace Code Search",
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        OpenWorld = false,
        UseStructuredContent = true,
        OutputSchemaType = typeof(BatchSearchOutput))]
    [Description(
        "Read-only code search with no side effects. Runs 1..20 text, regex, or glob queries across a registered workspace while respecting nested .gitignore rules and Gate 2 Hard Secret Denylist within an 8.8 KB UTF-8 budget. " +
        "Returns JSON { results: [{ queryIndex, matches, matchCount }], truncated, spillId, totalLines, totalBytes, hint } (paginate truncated outputs with read_slices(spillId); errors return { errorCode, gate, message, retryable } with IsError=true).")]
    public Task<CallToolResult> BatchSearchAsync(
        [MinLength(1), MaxLength(128)]
        [Description("Registered workspace alias.")] string workspace,
        [MinLength(1), MaxLength(20)]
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

    [McpServerTool(
        Name = "quick_outline",
        Title = "Extract File Symbol Outlines",
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        OpenWorld = false,
        UseStructuredContent = true,
        OutputSchemaType = typeof(QuickOutlineOutput))]
    [Description(
        "Read-only outline extractor with no side effects. Extracts lightweight symbol outlines [startLine, endLine] for 1..30 workspace files (C#, TS/JS, Python, SQL, JSON, YAML, markup) within an 8.8 KB UTF-8 budget. " +
        "Returns JSON { files: [{ path, language, symbols: [{ name, kind, startLine, endLine }] }], truncated, spillId, totalLines, totalBytes, hint } (errors return { errorCode, gate, message, retryable } with IsError=true).")]
    public Task<CallToolResult> QuickOutlineAsync(
        [MinLength(1), MaxLength(128)]
        [Description("Registered workspace alias.")] string workspace,
        [MinLength(1), MaxLength(30)]
        [Description("1 to 30 relative file paths inside the workspace.")] IReadOnlyList<string> paths,
        CancellationToken ct = default) =>
        ExecuteToolAsync(
            "quick_outline",
            () => mediator.SendAsync(new QuickOutlineQuery(workspace, paths ?? []), ct));

    [McpServerTool(
        Name = "read_slices",
        Title = "Read Bounded File Line Slices",
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        OpenWorld = false,
        UseStructuredContent = true,
        OutputSchemaType = typeof(ReadSlicesOutput))]
    [Description(
        "Read-only file slice reader with no side effects. Reads specific 1-based line ranges from 1..20 workspace files OR paginates an existing spillId within an 8.8 KB UTF-8 budget (slices XOR spillId), enforcing Gate 2 Hard Secret Denylist and secret redaction. " +
        "Returns JSON { chunks: [{ source, startLine, endLine, totalLines, content }], truncated, spillId, totalLines, totalBytes, hint } (errors return { errorCode, gate, message, retryable } with IsError=true).")]
    public Task<CallToolResult> ReadSlicesAsync(
        [MinLength(1), MaxLength(128)]
        [Description("Registered workspace alias (required when reading file slices).")] string? workspace = null,
        [MinLength(1), MaxLength(20)]
        [Description("1 to 20 file line-range slices (mutually exclusive with spillId).")] IReadOnlyList<FileSliceArg>? slices = null,
        [MinLength(1), MaxLength(64)]
        [Description("Spill cache ID (sp_YYYYMMDD_xxxxxxxx) to paginate (mutually exclusive with slices).")] string? spillId = null,
        [Range(1, int.MaxValue)]
        [Description("1-based start line when paginating spillId.")] int? startLine = null,
        [Range(1, int.MaxValue)]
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

    [McpServerTool(
        Name = "git_status_diff",
        Title = "Inspect Git Status and Diff",
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        OpenWorld = false,
        UseStructuredContent = true,
        OutputSchemaType = typeof(GitStatusDiffOutput))]
    [Description(
        "Read-only Git inspector with no side effects. Runs safe read-only git status or diff ('status', 'diff_unstaged', 'diff_staged', 'diff_stat') on a registered workspace with secret redaction and 8.8 KB UTF-8 spill pagination. " +
        "Returns JSON { branch, isOnProtectedBranch, output, truncated, spillId, totalLines, totalBytes, hint } (errors return { errorCode, gate, message, retryable } with IsError=true).")]
    public Task<CallToolResult> GitStatusDiffAsync(
        [MinLength(1), MaxLength(128)]
        [Description("Registered workspace alias.")] string workspace,
        [AllowedValues("status", "diff_unstaged", "diff_staged", "diff_stat")]
        [Description("Read-only mode: status, diff_unstaged, diff_staged, or diff_stat (default 'status').")] string mode = "status",
        [Description("Optional relative file or directory path inside the workspace.")] string? path = null,
        CancellationToken ct = default) =>
        ExecuteToolAsync(
            "git_status_diff",
            () => mediator.SendAsync(new GitStatusDiffQuery(workspace, mode, path), ct));

    [McpServerTool(
        Name = "load_sdlc_context",
        Title = "Load SDLC Context Catalog or Artifact",
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        OpenWorld = false,
        UseStructuredContent = true,
        OutputSchemaType = typeof(LoadSdlcContextOutput))]
    [Description(
        "Read-only SDLC context loader with no side effects. Inspects available SDLC artifacts (category='catalog') or loads a specific 'agent', 'rule', or 'skill' markdown from custom SdlcBundlePath or the built-in embedded SDLC pack (returns status='silent_skip' when neither is active). " +
        "Returns JSON { status, source, resolvedRelativePath, content, agents, rules, skills, hasVerifyGate, skillTriggers, truncated, spillId, hint } (errors return { errorCode, gate, message, retryable } with IsError=true).")]
    public Task<CallToolResult> LoadSdlcContextAsync(
        [AllowedValues("catalog", "agent", "rule", "skill")]
        [Description("SDLC category: 'catalog' (list available artifacts), 'agent', 'rule', or 'skill'.")] string category,
        [MinLength(1), MaxLength(64)]
        [Description("Artifact name matching ^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$ (required for 'agent', 'rule', 'skill'; omit for 'catalog').")] string? name = null,
        CancellationToken ct = default) =>
        ExecuteToolAsync(
            "load_sdlc_context",
            () => mediator.SendAsync(new LoadSdlcContextQuery(category, name), ct));

    [McpServerTool(
        Name = "apply_edits",
        Title = "Apply Atomic Workspace File Edits",
        ReadOnly = false,
        Destructive = true,
        Idempotent = false,
        OpenWorld = false,
        UseStructuredContent = true,
        OutputSchemaType = typeof(ApplyEditsOutput))]
    [Description(
        "Mutating workspace edit tool governed by Gate 1-5 security policies. Atomically applies 1..50 file operations ('edit', 'create', 'overwrite', 'delete') with TOCTOU SHA-256 verification, protected-branch locks, High-Risk manifest checks, and Gate 3-4 human approval (dryRun=true previews unified diff without writing disk). " +
        "Returns JSON { applied, dryRun, decision, files: [{ path, op, additions, deletions, newFileHash }], diffPreview } (errors return { errorCode, gate, message, retryable } with IsError=true).")]
    public Task<CallToolResult> ApplyEditsAsync(
        [MinLength(1), MaxLength(128)]
        [Description("Registered workspace alias.")] string workspace,
        [MinLength(1), MaxLength(50)]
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

    [McpServerTool(
        Name = "run_checks",
        Title = "Run Allowlisted Build and Test Checks",
        ReadOnly = false,
        Destructive = true,
        Idempotent = false,
        OpenWorld = false,
        UseStructuredContent = true,
        OutputSchemaType = typeof(RunChecksOutput))]
    [Description(
        "Controlled verification runner governed by Gate 1-5 security policies. Runs an allowlisted build/test command ('dotnet', 'npm', 'node', 'python', or read-only 'git') or preset 'verify_gate' through SdlcGuardrailBridge, Gate 3-4 approval, and per-process OS resource guards. " +
        "Returns JSON { exitCode, durationMs, commandSummary, output, truncated, spillId, hint } (errors return { errorCode, gate, message, retryable } with IsError=true).")]
    public Task<CallToolResult> RunChecksAsync(
        [MinLength(1), MaxLength(128)]
        [Description("Registered workspace alias.")] string workspace,
        [AllowedValues("verify_gate")]
        [Description("Optional preset ('verify_gate'); mutually exclusive with executable.")] string? preset = null,
        [Description("Optional flags for verify_gate: '--skip-security', '--strict'.")] IReadOnlyList<string>? presetFlags = null,
        [AllowedValues("dotnet", "npm", "node", "python", "git")]
        [Description("Allowlisted executable: 'dotnet', 'npm', 'node', 'python', or 'git'; mutually exclusive with preset.")] string? executable = null,
        [Description("Direct ArgumentList passed without shell wrapper.")] IReadOnlyList<string>? arguments = null,
        [Description("Optional relative working directory inside the workspace (default '.').")] string? cwd = null,
        [Range(1, 600)]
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
            Content = [new TextContentBlock { Text = json }],
            StructuredContent = JsonSerializer.SerializeToElement(result.Value, JsonOptions)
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
