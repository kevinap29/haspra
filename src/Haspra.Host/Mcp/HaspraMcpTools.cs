using System.Text.Json;
using Haspra.Core.Common;
using Haspra.Core.Features.McpTools;
using Haspra.Core.Mediator;
using Haspra.Host.Authentication;

namespace Haspra.Host.Mcp;

public sealed record McpTextContentBlock(string Type, string Text);

public sealed record McpCallToolResult(IReadOnlyList<McpTextContentBlock> Content, bool IsError);

public sealed class HaspraMcpTools(IMediator mediator)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<McpCallToolResult> CallToolAsync(string toolName, JsonElement arguments, CancellationToken ct)
    {
        try
        {
            return toolName switch
            {
                "list_workspaces" => ToToolResult(await mediator.SendAsync(new ListWorkspacesQuery(), ct).ConfigureAwait(false)),
                "batch_search" => ToToolResult(await mediator.SendAsync(DeserializeOrThrow<BatchSearchQuery>(arguments), ct).ConfigureAwait(false)),
                "quick_outline" => ToToolResult(await mediator.SendAsync(DeserializeOrThrow<QuickOutlineQuery>(arguments), ct).ConfigureAwait(false)),
                "read_slices" => ToToolResult(await mediator.SendAsync(DeserializeOrThrow<ReadSlicesQuery>(arguments), ct).ConfigureAwait(false)),
                "git_status_diff" => ToToolResult(await mediator.SendAsync(DeserializeOrThrow<GitStatusDiffQuery>(arguments), ct).ConfigureAwait(false)),
                "load_sdlc_context" => ToToolResult(await mediator.SendAsync(DeserializeOrThrow<LoadSdlcContextQuery>(arguments), ct).ConfigureAwait(false)),
                _ => ErrorResult(new HaspraError(HaspraErrorCodes.ValidationFailed, 1, $"Unknown MCP tool '{toolName}'.", false))
            };
        }
        catch (JsonException ex)
        {
            return ErrorResult(new HaspraError(HaspraErrorCodes.ValidationFailed, 1, $"Invalid tool arguments JSON: {ex.Message}", false));
        }
    }

    public static object[] GetToolDefinitions() =>
    [
        new { name = "list_workspaces", description = "List enabled workspaces with policy, autoApproveOverride, current Git branch, and protected branch status.", inputSchema = new { type = "object", properties = new { } } },
        new { name = "batch_search", description = "Run 1..20 text, regex, or glob queries across a workspace respecting nested .gitignore and secret denylist.", inputSchema = new { type = "object", required = new[] { "workspace", "queries" }, properties = new { workspace = new { type = "string" }, queries = new { type = "array" } } } },
        new { name = "quick_outline", description = "Extract lightweight symbol outline [startLine, endLine] for 1..30 workspace files.", inputSchema = new { type = "object", required = new[] { "workspace", "paths" }, properties = new { workspace = new { type = "string" }, paths = new { type = "array" } } } },
        new { name = "read_slices", description = "Read specific line ranges from workspace files OR paginate a spillId within the 8.8 KB UTF-8 budget.", inputSchema = new { type = "object", properties = new { workspace = new { type = "string" }, slices = new { type = "array" }, spillId = new { type = "string" }, startLine = new { type = "integer" }, endLine = new { type = "integer" } } } },
        new { name = "git_status_diff", description = "Run read-only git status or diff (unstaged, staged, stat) on a workspace.", inputSchema = new { type = "object", required = new[] { "workspace" }, properties = new { workspace = new { type = "string" }, mode = new { type = "string" }, path = new { type = "string" } } } },
        new { name = "load_sdlc_context", description = "Load SDLC agent, rule, or skill markdown from configured SdlcBundlePath (silent_skip when unset).", inputSchema = new { type = "object", required = new[] { "category", "name" }, properties = new { category = new { type = "string" }, name = new { type = "string" } } } }
    ];

    private static T DeserializeOrThrow<T>(JsonElement element)
    {
        if (element.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            throw new JsonException("Missing arguments object.");
        return element.Deserialize<T>(JsonOptions) ?? throw new JsonException($"Could not deserialize arguments to {typeof(T).Name}.");
    }

    private static McpCallToolResult ToToolResult<T>(Result<T> result) =>
        result.IsFailure
            ? ErrorResult(result.Error!)
            : new McpCallToolResult([new McpTextContentBlock("text", JsonSerializer.Serialize(result.Value, JsonOptions))], IsError: false);

    private static McpCallToolResult ErrorResult(HaspraError error) =>
        new([new McpTextContentBlock("text", JsonSerializer.Serialize(new
        {
            errorCode = error.ErrorCode,
            gate = error.Gate,
            message = error.Message,
            retryable = error.Retryable,
            validationErrors = error.ValidationErrors
        }, JsonOptions))], IsError: true);
}

public static class McpStreamableHttpEndpoints
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static IEndpointRouteBuilder MapHaspraMcpEndpoint(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/mcp")
            .RequireAuthorization(HaspraMcpBearerAuthenticationOptions.SchemeName);

        group.MapPost("", async (HttpContext ctx, HaspraMcpTools tools, CancellationToken ct) =>
        {
            using var doc = await JsonDocument.ParseAsync(ctx.Request.Body, cancellationToken: ct).ConfigureAwait(false);
            var root = doc.RootElement;
            var id = root.TryGetProperty("id", out var idEl) ? idEl.Clone() : (JsonElement?)null;
            var method = root.TryGetProperty("method", out var mEl) ? mEl.GetString() : null;

            if (string.IsNullOrWhiteSpace(method))
                return Results.Json(new { jsonrpc = "2.0", id, error = new { code = -32600, message = "Invalid JSON-RPC request: missing method." } }, JsonOptions);

            if (method == "initialize")
                return Results.Json(new { jsonrpc = "2.0", id, result = new { protocolVersion = "2025-03-26", capabilities = new { tools = new { listChanged = false } }, serverInfo = new { name = "haspra", version = "1.0.0" } } }, JsonOptions);

            if (method == "notifications/initialized")
                return Results.StatusCode(StatusCodes.Status202Accepted);

            if (method == "ping")
                return Results.Json(new { jsonrpc = "2.0", id, result = new { } }, JsonOptions);

            if (method == "tools/list")
                return Results.Json(new { jsonrpc = "2.0", id, result = new { tools = HaspraMcpTools.GetToolDefinitions() } }, JsonOptions);

            if (method == "tools/call")
            {
                if (!root.TryGetProperty("params", out var paramsEl) ||
                    !paramsEl.TryGetProperty("name", out var nameEl) ||
                    string.IsNullOrWhiteSpace(nameEl.GetString()))
                    return Results.Json(new { jsonrpc = "2.0", id, error = new { code = -32602, message = "Missing tool name in params." } }, JsonOptions);

                var argsEl = paramsEl.TryGetProperty("arguments", out var aEl) ? aEl : default;
                var callResult = await tools.CallToolAsync(nameEl.GetString()!, argsEl, ct).ConfigureAwait(false);
                return Results.Json(new { jsonrpc = "2.0", id, result = new { content = callResult.Content, isError = callResult.IsError } }, JsonOptions);
            }

            return Results.Json(new { jsonrpc = "2.0", id, error = new { code = -32601, message = $"Method not found: {method}" } }, JsonOptions);
        });

        group.MapGet("", async (HttpContext ctx, CancellationToken ct) =>
        {
            ctx.Response.Headers.ContentType = "text/event-stream";
            ctx.Response.Headers.CacheControl = "no-store";
            await ctx.Response.WriteAsync(": haspra-mcp-stateless-ready\n\n", ct).ConfigureAwait(false);
            await ctx.Response.Body.FlushAsync(ct).ConfigureAwait(false);
        });

        group.MapDelete("", () => Results.Ok(new { status = "closed" }));

        return app;
    }
}
