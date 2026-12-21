using System.Text;
using System.Text.Json;
using Haspra.Core.Common;
using Haspra.Core.Features.Approvals;
using Haspra.Core.Features.Audit;
using Haspra.Core.Features.Processes;
using Haspra.Core.Features.Security;
using Haspra.Core.Features.Settings;
using Haspra.Core.Features.Workspaces;
using Haspra.Core.Mediator;
using Haspra.Host.Middleware;
using Haspra.Host.Services;
using Microsoft.Extensions.Options;

namespace Haspra.Host.Endpoints;

public static class AdminApiEndpoints
{
    private const string EmbeddedUiResourceName = "Haspra.Host.wwwroot.index.html";
    private const string EmbeddedUiResourceSuffix = "wwwroot.index.html";
    private const string ModePlaceholder = """<meta name="haspra-mode" content="mock" />""";
    private const string ModeLiveReplacement = """<meta name="haspra-mode" content="live" />""";
    private const string CsrfPlaceholder = """<meta name="haspra-csrf" content="proto-csrf-nonce-20261215" />""";
    private const string ScriptPlaceholder = """<script type="module" src="/admin/assets/js/main.js"></script>""";

    public static readonly IReadOnlyList<(string AssetPath, string ContentType)> EmbeddedAdminAssetCatalog =
        Array.AsReadOnly<(string AssetPath, string ContentType)>(
        [
            ("css/tokens.css", "text/css; charset=utf-8"),
            ("css/layout.css", "text/css; charset=utf-8"),
            ("css/console.css", "text/css; charset=utf-8"),
            ("css/workspaces.css", "text/css; charset=utf-8"),
            ("css/overlays.css", "text/css; charset=utf-8"),
            ("js/utils.js", "text/javascript; charset=utf-8"),
            ("js/api-client.js", "text/javascript; charset=utf-8"),
            ("js/notifications.js", "text/javascript; charset=utf-8"),
            ("js/main.js", "text/javascript; charset=utf-8"),
            ("js/ui/header-banners.js", "text/javascript; charset=utf-8"),
            ("js/ui/approvals.js", "text/javascript; charset=utf-8"),
            ("js/ui/processes.js", "text/javascript; charset=utf-8"),
            ("js/ui/audit-terminal.js", "text/javascript; charset=utf-8"),
            ("js/ui/workspaces.js", "text/javascript; charset=utf-8"),
            ("js/ui/credentials.js", "text/javascript; charset=utf-8"),
            ("js/ui/session-drawer.js", "text/javascript; charset=utf-8")
        ]);

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly Lazy<string> EmbeddedAdminHtmlTemplate = new(LoadEmbeddedAdminHtmlTemplate);
    private static readonly Lazy<IReadOnlyDictionary<string, EmbeddedAdminAsset>> EmbeddedAdminAssets = new(LoadEmbeddedAdminAssets);

    public static IEndpointRouteBuilder MapHaspraAdminEndpoints(this IEndpointRouteBuilder app)
    {
        // 0. Embedded Admin UI (GET / — Admin Port :5101 ONLY)
        app.MapGet("/", (
            HttpContext context,
            IOptions<HaspraOptions> options,
            AdminNonceProvider nonceProvider) =>
        {
            if (!DualPortSecurityMiddleware.IsAdminPortRequest(context, options.Value))
            {
                return Results.NotFound();
            }

            var renderedHtml = RenderEmbeddedAdminHtml(EmbeddedAdminHtmlTemplate.Value, nonceProvider);
            return Results.Content(renderedHtml, "text/html; charset=utf-8");
        }).AllowAnonymous();

        // 0b. Embedded Admin UI Static Assets (GET /admin/assets/{**assetPath} — Admin Port :5101 ONLY, explicit allowlist)
        app.MapGet("/admin/assets/{**assetPath}", (
            string? assetPath,
            HttpContext context,
            IOptions<HaspraOptions> options) =>
        {
            if (!DualPortSecurityMiddleware.IsAdminPortRequest(context, options.Value))
            {
                return Results.NotFound();
            }

            if (string.IsNullOrEmpty(assetPath) ||
                !EmbeddedAdminAssets.Value.TryGetValue(assetPath, out var asset))
            {
                return Results.NotFound();
            }

            return Results.Bytes(asset.Bytes, asset.ContentType);
        }).AllowAnonymous();

        var api = app.MapGroup("/admin/api").AllowAnonymous();

        // 1. Bootstrap Snapshot (GET /admin/api/state)
        api.MapGet("/state", async (IMediator mediator, CancellationToken ct) =>
        {
            var res = await mediator.SendAsync(new GetBootstrapStateQuery(), ct).ConfigureAwait(false);
            return ToResult(res);
        });

        // 2. SSE Live Stream (GET /admin/api/stream)
        api.MapGet("/stream", async (
            HttpContext context,
            SseEventHub sseHub,
            IMediator mediator,
            IOutputRedactor outputRedactor,
            CancellationToken ct) =>
        {
            context.Response.StatusCode = StatusCodes.Status200OK;
            context.Response.ContentType = "text/event-stream; charset=utf-8";
            context.Response.Headers["Cache-Control"] = "no-store";
            context.Response.Headers["X-Accel-Buffering"] = "no";

            var lastEventId = context.Request.Headers["Last-Event-ID"].FirstOrDefault();
            var reader = sseHub.Subscribe(
                lastEventId,
                out var subscriberId,
                out var needsSnapshot,
                out var replayEvents,
                out var snapshotEventId);

            var highestSentSeq = 0L;

            try
            {
                await WriteSseRawAsync(context.Response, "retry: 3000\n\n", ct).ConfigureAwait(false);

                if (needsSnapshot)
                {
                    var stateRes = await mediator.SendAsync(new GetBootstrapStateQuery(), ct).ConfigureAwait(false);
                    if (stateRes.IsSuccess)
                    {
                        var snapshotJson = outputRedactor.Redact(JsonSerializer.Serialize(stateRes.Value, JsonOptions));
                        await WriteSseEventAsync(context.Response, snapshotEventId, "snapshot", snapshotJson, ct)
                            .ConfigureAwait(false);
                        if (TryExtractSeq(snapshotEventId, out var snapSeq))
                        {
                            highestSentSeq = snapSeq;
                        }
                    }
                }
                else
                {
                    foreach (var ev in replayEvents)
                    {
                        await WriteSseEventAsync(context.Response, ev.EventId, ev.EventName, ev.DataJson, ct)
                            .ConfigureAwait(false);
                        highestSentSeq = Math.Max(highestSentSeq, ev.Sequence);
                    }
                }

                var keepaliveInterval = sseHub.KeepaliveInterval <= TimeSpan.Zero
                    ? TimeSpan.FromSeconds(15)
                    : sseHub.KeepaliveInterval;

                using var keepaliveTimer = new PeriodicTimer(keepaliveInterval);
                var waitReadTask = reader.WaitToReadAsync(ct).AsTask();
                var waitTickTask = keepaliveTimer.WaitForNextTickAsync(ct).AsTask();

                while (!ct.IsCancellationRequested)
                {
                    var completed = await Task.WhenAny(waitReadTask, waitTickTask).ConfigureAwait(false);
                    if (completed == waitReadTask)
                    {
                        if (!await waitReadTask.ConfigureAwait(false))
                        {
                            break;
                        }

                        while (reader.TryRead(out var ev))
                        {
                            if (ev.Sequence <= highestSentSeq) continue;
                            await WriteSseEventAsync(context.Response, ev.EventId, ev.EventName, ev.DataJson, ct)
                                .ConfigureAwait(false);
                            highestSentSeq = ev.Sequence;
                        }

                        waitReadTask = reader.WaitToReadAsync(ct).AsTask();
                    }
                    else
                    {
                        if (!await waitTickTask.ConfigureAwait(false))
                        {
                            break;
                        }

                        await WriteSseRawAsync(context.Response, ": keepalive\n\n", ct).ConfigureAwait(false);
                        waitTickTask = keepaliveTimer.WaitForNextTickAsync(ct).AsTask();
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                sseHub.Unsubscribe(subscriberId);
            }
        });

        // 3. Resolve Gate 4 Pending Approval (POST /admin/api/approvals/{id}/resolve)
        api.MapPost("/approvals/{id}/resolve", async (
            string id,
            ResolveApprovalBody body,
            IMediator mediator,
            CancellationToken ct) =>
        {
            var res = await mediator.SendAsync(
                new ResolveApprovalCommand(id, body.Decision ?? string.Empty, body.SessionScope, body.Reason),
                ct).ConfigureAwait(false);
            return ToResult(res);
        });

        // 4-6. Session Rules (GET, DELETE /{id} incl. /all alias, DELETE /)
        api.MapGet("/session-rules", async (IMediator mediator, CancellationToken ct) =>
        {
            var res = await mediator.SendAsync(new GetSessionRulesQuery(), ct).ConfigureAwait(false);
            return ToResult(res);
        });

        api.MapDelete("/session-rules", async (IMediator mediator, CancellationToken ct) =>
        {
            var res = await mediator.SendAsync(new ClearSessionRulesCommand(), ct).ConfigureAwait(false);
            return res.IsSuccess ? Results.Ok(new { cleared = true }) : ToErrorResult(res.Error!);
        });

        api.MapDelete("/session-rules/{id}", async (string id, IMediator mediator, CancellationToken ct) =>
        {
            if (string.Equals(id, "all", StringComparison.OrdinalIgnoreCase))
            {
                var clearRes = await mediator.SendAsync(new ClearSessionRulesCommand(), ct).ConfigureAwait(false);
                return clearRes.IsSuccess ? Results.Ok(new { cleared = true }) : ToErrorResult(clearRes.Error!);
            }

            var delRes = await mediator.SendAsync(new DeleteSessionRuleCommand(id), ct).ConfigureAwait(false);
            return delRes.IsSuccess ? Results.Ok(new { deleted = true, id }) : ToErrorResult(delRes.Error!);
        });

        // 7-8. System Controls (Auto-Approve & Loop Breaker Dismiss; Pause is in DiscoveryAndHealthEndpoints)
        api.MapPost("/controls/auto-approve", async (
            SetAutoApproveBody body,
            IMediator mediator,
            CancellationToken ct) =>
        {
            var res = await mediator.SendAsync(new SetAutoApproveCommand(body.Mode ?? string.Empty), ct).ConfigureAwait(false);
            return ToResult(res);
        });

        api.MapPost("/controls/loop-breaker/dismiss", async (IMediator mediator, CancellationToken ct) =>
        {
            var res = await mediator.SendAsync(new DismissLoopBreakerCommand(), ct).ConfigureAwait(false);
            return ToResult(res);
        });

        // 9-10. Processes (GET active, POST /{pid}/kill)
        api.MapGet("/processes", async (IMediator mediator, CancellationToken ct) =>
        {
            var res = await mediator.SendAsync(new GetActiveProcessesQuery(), ct).ConfigureAwait(false);
            return ToResult(res);
        });

        api.MapPost("/processes/{pid:int}/kill", async (int pid, IMediator mediator, CancellationToken ct) =>
        {
            var res = await mediator.SendAsync(new KillProcessCommand(pid), ct).ConfigureAwait(false);
            return ToResult(res);
        });

        // 11-14. Workspaces CRUD (GET, POST, PUT /{alias}, DELETE /{alias})
        api.MapGet("/workspaces", async (IMediator mediator, CancellationToken ct) =>
        {
            var res = await mediator.SendAsync(new GetWorkspacesQuery(), ct).ConfigureAwait(false);
            return ToResult(res);
        });

        api.MapPost("/workspaces", async (
            WorkspaceUpsertBody body,
            IMediator mediator,
            CancellationToken ct) =>
        {
            var cmd = new CreateWorkspaceCommand(
                Alias: body.Alias ?? string.Empty,
                RootPath: body.RootPath ?? string.Empty,
                Enabled: body.Enabled ?? true,
                Policy: body.Policy ?? "AskApprove",
                AutoApproveOverride: body.AutoApproveOverride ?? "FollowGlobal",
                ProtectedBranches: body.ProtectedBranches);

            var res = await mediator.SendAsync(cmd, ct).ConfigureAwait(false);
            return res.IsSuccess
                ? Results.Created($"/admin/api/workspaces/{res.Value!.Alias}", res.Value)
                : ToErrorResult(res.Error!);
        });

        api.MapPut("/workspaces/{alias}", async (
            string alias,
            WorkspaceUpsertBody body,
            IMediator mediator,
            CancellationToken ct) =>
        {
            var cmd = new UpdateWorkspaceCommand(
                Alias: alias,
                RootPath: body.RootPath ?? string.Empty,
                Enabled: body.Enabled ?? true,
                Policy: body.Policy ?? "AskApprove",
                AutoApproveOverride: body.AutoApproveOverride ?? "FollowGlobal",
                ProtectedBranches: body.ProtectedBranches);

            var res = await mediator.SendAsync(cmd, ct).ConfigureAwait(false);
            return ToResult(res);
        });

        api.MapDelete("/workspaces/{alias}", async (string alias, IMediator mediator, CancellationToken ct) =>
        {
            var res = await mediator.SendAsync(new DeleteWorkspaceCommand(alias), ct).ConfigureAwait(false);
            return res.IsSuccess ? Results.Ok(new { deleted = true, alias }) : ToErrorResult(res.Error!);
        });

        // 15-19. Security: OAuth Secret / Sessions & Static PAT Rotation
        api.MapPost("/security/oauth/rotate-secret", async (
            RotateModeBody body,
            IMediator mediator,
            CancellationToken ct) =>
        {
            var res = await mediator.SendAsync(new RotateOAuthSecretCommand(body.Mode ?? string.Empty), ct).ConfigureAwait(false);
            return ToResult(res);
        });

        api.MapPost("/security/oauth/revoke-previous-secret", async (IMediator mediator, CancellationToken ct) =>
        {
            var res = await mediator.SendAsync(new RevokePreviousOAuthSecretCommand(), ct).ConfigureAwait(false);
            return ToResult(res);
        });

        api.MapPost("/security/oauth/revoke-sessions", async (IMediator mediator, CancellationToken ct) =>
        {
            var res = await mediator.SendAsync(new RevokeOAuthSessionsCommand(), ct).ConfigureAwait(false);
            return ToResult(res);
        });

        api.MapPost("/security/token/rotate", async (
            RotateModeBody body,
            IMediator mediator,
            CancellationToken ct) =>
        {
            var res = await mediator.SendAsync(new RotateTokenCommand(body.Mode ?? string.Empty), ct).ConfigureAwait(false);
            return ToResult(res);
        });

        api.MapPost("/security/token/revoke-previous", async (IMediator mediator, CancellationToken ct) =>
        {
            var res = await mediator.SendAsync(new RevokePreviousTokenCommand(), ct).ConfigureAwait(false);
            return ToResult(res);
        });

        // 20-21. Audit Query & NDJSON Export
        api.MapGet("/audit", async (
            int? limit,
            string? decision,
            string? workspace,
            string? q,
            IMediator mediator,
            CancellationToken ct) =>
        {
            var res = await mediator.SendAsync(new GetAuditLogsQuery(limit, decision, workspace, q), ct).ConfigureAwait(false);
            return ToResult(res);
        });

        api.MapGet("/audit/export", async (HttpContext context, IMediator mediator, CancellationToken ct) =>
        {
            context.Response.StatusCode = StatusCodes.Status200OK;
            context.Response.ContentType = "application/x-ndjson; charset=utf-8";
            context.Response.Headers["Content-Disposition"] = "attachment; filename=\"haspra-audit.jsonl\"";
            await mediator.SendAsync(new ExportAuditJsonlCommand(context.Response.Body), ct).ConfigureAwait(false);
        });

        // 22-23. Runtime Settings: SDLC Guardrail Bundle Validation & Live Update
        api.MapPost("/settings/sdlc-bundle/validate", async (
            SdlcBundlePathBody body,
            IMediator mediator,
            CancellationToken ct) =>
        {
            var res = await mediator.SendAsync(new ValidateSdlcBundleQuery(body.Path), ct).ConfigureAwait(false);
            return ToResult(res);
        });

        api.MapPut("/settings/sdlc-bundle", async (
            SdlcBundlePathBody body,
            IMediator mediator,
            CancellationToken ct) =>
        {
            var res = await mediator.SendAsync(new UpdateSdlcBundleCommand(body.Path), ct).ConfigureAwait(false);
            return ToResult(res);
        });

        // 24. Runtime Settings: Embedded Bundle-Agnostic Gemini Web Skill Template
        api.MapGet("/settings/gemini-skill", () =>
            Results.Json(
                new GeminiSkillTemplateDto(
                    SkillName: EmbeddedSkillTemplateProvider.SkillName,
                    FileName: EmbeddedSkillTemplateProvider.TemplateFileName,
                    Markdown: EmbeddedSkillTemplateProvider.GetGeminiWorkspaceSkillMarkdown()),
                JsonOptions));

        return app;
    }

    private static string LoadEmbeddedAdminHtmlTemplate()
    {
        var assembly = typeof(AdminApiEndpoints).Assembly;
        var resourceName = assembly.GetManifestResourceInfo(EmbeddedUiResourceName) is not null
            ? EmbeddedUiResourceName
            : assembly.GetManifestResourceNames()
                .SingleOrDefault(name => name.EndsWith(EmbeddedUiResourceSuffix, StringComparison.OrdinalIgnoreCase));

        if (string.IsNullOrEmpty(resourceName))
        {
            throw new InvalidOperationException(
                $"Embedded Admin UI resource '{EmbeddedUiResourceName}' was not found in assembly '{assembly.GetName().Name}'.");
        }

        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Failed to open embedded Admin UI resource '{resourceName}'.");
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    public static string ToEmbeddedResourceDotPath(string assetPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assetPath);

        var segments = assetPath.TrimStart('/').Split('/');
        for (var i = 0; i < segments.Length - 1; i++)
        {
            segments[i] = segments[i].Replace('-', '_');
        }

        return string.Join('.', segments);
    }

    private static IReadOnlyDictionary<string, EmbeddedAdminAsset> LoadEmbeddedAdminAssets()
    {
        var assembly = typeof(AdminApiEndpoints).Assembly;
        var allResources = assembly.GetManifestResourceNames();
        var map = new Dictionary<string, EmbeddedAdminAsset>(EmbeddedAdminAssetCatalog.Count, StringComparer.Ordinal);

        foreach (var (assetPath, contentType) in EmbeddedAdminAssetCatalog)
        {
            var dotPath = ToEmbeddedResourceDotPath(assetPath);
            var exactName = $"Haspra.Host.wwwroot.{dotPath}";
            var suffix = $"wwwroot.{dotPath}";

            var resourceName = assembly.GetManifestResourceInfo(exactName) is not null
                ? exactName
                : allResources.SingleOrDefault(name => name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));

            if (string.IsNullOrEmpty(resourceName))
            {
                throw new InvalidOperationException(
                    $"Embedded Admin UI asset '{exactName}' was not found in assembly '{assembly.GetName().Name}'.");
            }

            using var stream = assembly.GetManifestResourceStream(resourceName)
                ?? throw new InvalidOperationException($"Failed to open embedded Admin UI asset '{resourceName}'.");
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            map[assetPath] = new EmbeddedAdminAsset(ms.ToArray(), contentType);
        }

        return map;
    }

    internal static string RenderEmbeddedAdminHtml(string template, AdminNonceProvider nonceProvider)
    {
        var html = ReplaceExactlyOnce(template, ModePlaceholder, ModeLiveReplacement, "haspra-mode");
        html = ReplaceExactlyOnce(
            html,
            CsrfPlaceholder,
            $"""<meta name="haspra-csrf" content="{nonceProvider.CsrfNonce}" />""",
            "haspra-csrf");
        html = ReplaceExactlyOnce(
            html,
            ScriptPlaceholder,
            $"""<script type="module" src="/admin/assets/js/main.js" nonce="{nonceProvider.CspScriptNonce}"></script>""",
            "script");
        return html;
    }

    private sealed record EmbeddedAdminAsset(byte[] Bytes, string ContentType);

    private static string ReplaceExactlyOnce(string source, string placeholder, string replacement, string label)
    {
        var firstIdx = source.IndexOf(placeholder, StringComparison.Ordinal);
        if (firstIdx < 0)
        {
            throw new InvalidOperationException(
                $"Embedded Admin UI template is missing required placeholder '{label}'.");
        }

        var secondIdx = source.IndexOf(placeholder, firstIdx + placeholder.Length, StringComparison.Ordinal);
        if (secondIdx >= 0)
        {
            throw new InvalidOperationException(
                $"Embedded Admin UI template contains duplicate placeholder '{label}'.");
        }

        return string.Concat(
            source.AsSpan(0, firstIdx),
            replacement,
            source.AsSpan(firstIdx + placeholder.Length));
    }

    private static IResult ToResult<T>(Result<T> result) =>
        result.IsSuccess ? Results.Ok(result.Value) : ToErrorResult(result.Error!);

    private static IResult ToErrorResult(HaspraError error)
    {
        var statusCode = error.ErrorCode switch
        {
            HaspraErrorCodes.WorkspaceNotFound or
            HaspraErrorCodes.ApprovalNotFound or
            HaspraErrorCodes.ProcessNotFound or
            HaspraErrorCodes.SessionRuleNotFound => StatusCodes.Status404NotFound,

            HaspraErrorCodes.WorkspaceAlreadyExists or
            HaspraErrorCodes.ApprovalAlreadyResolved => StatusCodes.Status409Conflict,

            HaspraErrorCodes.CsrfInvalid => StatusCodes.Status403Forbidden,

            HaspraErrorCodes.AtomicCommitFailed or
            HaspraErrorCodes.InternalError => StatusCodes.Status500InternalServerError,

            _ => StatusCodes.Status400BadRequest
        };

        return Results.Json(
            new
            {
                errorCode = error.ErrorCode,
                message = error.Message,
                validationErrors = error.ValidationErrors
            },
            JsonOptions,
            statusCode: statusCode);
    }

    private static async Task WriteSseEventAsync(
        HttpResponse response,
        string eventId,
        string eventName,
        string dataJson,
        CancellationToken ct)
    {
        var frame = $"id: {eventId}\nevent: {eventName}\ndata: {dataJson}\n\n";
        await WriteSseRawAsync(response, frame, ct).ConfigureAwait(false);
    }

    private static async Task WriteSseRawAsync(HttpResponse response, string text, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        await response.Body.WriteAsync(bytes, ct).ConfigureAwait(false);
        await response.Body.FlushAsync(ct).ConfigureAwait(false);
    }

    private static bool TryExtractSeq(string eventId, out long seq)
    {
        seq = 0;
        var sep = eventId.IndexOf(':');
        return sep > 0 && long.TryParse(eventId[(sep + 1)..], out seq);
    }

    public sealed record ResolveApprovalBody(string? Decision, string? SessionScope = null, string? Reason = null);
    public sealed record SetAutoApproveBody(string? Mode);
    public sealed record RotateModeBody(string? Mode);
    public sealed record SdlcBundlePathBody(string? Path = null);
    public sealed record GeminiSkillTemplateDto(string SkillName, string FileName, string Markdown);
    public sealed record WorkspaceUpsertBody(
        string? Alias = null,
        string? RootPath = null,
        bool? Enabled = null,
        string? Policy = null,
        string? AutoApproveOverride = null,
        IReadOnlyList<string>? ProtectedBranches = null);
}
