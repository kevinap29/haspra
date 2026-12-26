using System.Text;
using System.Text.Json;
using FluentValidation;
using Haspra.Core.Common;
using Haspra.Core.Data;
using Haspra.Core.Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Haspra.Core.Features.McpTools;

public sealed record BatchSearchQueryItem(
    string Type,
    string Pattern,
    string? Path = null,
    bool CaseSensitive = true,
    int ContextLines = 0,
    int MaxResults = 40,
    string OutputMode = "content");

public sealed record BatchSearchQuery(
    string Workspace,
    IReadOnlyList<BatchSearchQueryItem> Queries)
    : IRequest<Result<BatchSearchOutput>>, IMcpToolRequest
{
    public string ToolName => "batch_search";
    public string WorkspaceAlias => Workspace;
    public IReadOnlyList<string> TargetRelativePaths =>
        Queries?.Where(q => !string.IsNullOrWhiteSpace(q.Path)).Select(q => q.Path!).ToList() ?? [];
}

public sealed record BatchSearchResultItemDto(
    int QueryIndex,
    IReadOnlyList<string> Matches,
    int MatchCount);

public sealed record BatchSearchOutput(
    IReadOnlyList<BatchSearchResultItemDto> Results,
    bool Truncated,
    string? SpillId = null,
    int? TotalLines = null,
    int? TotalBytes = null,
    string? Hint = null);

public sealed class BatchSearchQueryValidator : AbstractValidator<BatchSearchQuery>
{
    private static readonly HashSet<string> ValidTypes = new(StringComparer.OrdinalIgnoreCase) { "text", "regex", "glob" };
    private static readonly HashSet<string> ValidOutputModes = new(StringComparer.OrdinalIgnoreCase) { "content", "files_with_matches", "count" };

    public BatchSearchQueryValidator()
    {
        RuleFor(x => x.Workspace).NotEmpty().WithMessage("Workspace alias is required.");
        RuleFor(x => x.Queries)
            .NotNull()
            .Must(q => q.Count is >= 1 and <= 20)
            .WithMessage("Queries must contain between 1 and 20 items.");

        RuleForEach(x => x.Queries).ChildRules(q =>
        {
            q.RuleFor(i => i.Type)
                .Must(t => !string.IsNullOrWhiteSpace(t) && ValidTypes.Contains(t))
                .WithMessage("Query type must be 'text', 'regex', or 'glob'.");
            q.RuleFor(i => i.Pattern).NotEmpty().WithMessage("Query pattern is required.");
            q.RuleFor(i => i.ContextLines).InclusiveBetween(0, 10);
            q.RuleFor(i => i.MaxResults).InclusiveBetween(1, 100);
            q.RuleFor(i => i.OutputMode)
                .Must(m => string.IsNullOrWhiteSpace(m) || ValidOutputModes.Contains(m))
                .WithMessage("OutputMode must be 'content', 'files_with_matches', or 'count'.");
        });
    }
}

public sealed class BatchSearchHandler(
    IDbContextFactory<HaspraDbContext> dbContextFactory,
    ICodeSearchEngine searchEngine,
    ISpillCacheStore spillCacheStore,
    IOutputRedactor outputRedactor,
    IOptions<HaspraOptions> options,
    IHaspraRequestContext? requestContext = null)
    : IRequestHandler<BatchSearchQuery, Result<BatchSearchOutput>>
{
    private static readonly JsonSerializerOptions CompactJsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly JsonSerializerOptions IndentedJsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public async Task<Result<BatchSearchOutput>> HandleAsync(BatchSearchQuery request, CancellationToken ct = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var ws = await db.Workspaces.AsNoTracking().FirstOrDefaultAsync(w => w.Alias == request.Workspace, ct).ConfigureAwait(false);
        if (ws is null)
        {
            return Result<BatchSearchOutput>.Failure(HaspraErrorCodes.WorkspaceNotFound, 2, $"Workspace '{request.Workspace}' not found.");
        }

        var engineQueries = request.Queries.Select(q => new CodeSearchQuery(
            Type: q.Type.ToLowerInvariant(),
            Pattern: q.Pattern,
            Path: q.Path,
            CaseSensitive: q.CaseSensitive,
            ContextLines: q.ContextLines,
            MaxResults: q.MaxResults,
            OutputMode: string.IsNullOrWhiteSpace(q.OutputMode) ? "content" : q.OutputMode.ToLowerInvariant())).ToList();

        var searchRes = await searchEngine.SearchAsync(ws.RootPath, engineQueries, ct).ConfigureAwait(false);
        if (searchRes.IsFailure)
        {
            return Result<BatchSearchOutput>.Failure(searchRes.Error!);
        }

        var redactedResults = searchRes.Value!.Select(r => new BatchSearchResultItemDto(
            r.QueryIndex,
            r.Matches.Select(outputRedactor.Redact).ToList(),
            r.MatchCount)).ToList();

        var fullEnvelope = new BatchSearchOutput(redactedResults, false);
        var envelopeBytes = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(fullEnvelope, CompactJsonOptions));
        var maxInlineBytes = options.Value.SpillCache.MaxInlineBytes;
        if (envelopeBytes <= maxInlineBytes)
        {
            if (requestContext is not null)
            {
                requestContext.AuditRawBytes = envelopeBytes;
                requestContext.AuditOutputBytes = envelopeBytes;
                requestContext.AuditOutputCapBytes = maxInlineBytes;
            }

            return Result<BatchSearchOutput>.Success(fullEnvelope);
        }

        // Write multi-line indented JSON to spill file so read_slices(spillId, startLine, endLine) can paginate cleanly
        const string spillHint = "Use read_slices with spillId + startLine/endLine";
        var indentedForSpill = JsonSerializer.Serialize(redactedResults, IndentedJsonOptions);
        var budget = await spillCacheStore.ApplyBudgetAsync(indentedForSpill, ct).ConfigureAwait(false);

        var trimmedResults = new List<BatchSearchResultItemDto>(redactedResults.Count);

        foreach (var item in redactedResults)
        {
            var fittedMatches = new List<string>();
            foreach (var match in item.Matches)
            {
                fittedMatches.Add(match);
                var candidateResults = new List<BatchSearchResultItemDto>(trimmedResults)
                {
                    new(item.QueryIndex, fittedMatches, item.MatchCount)
                };
                var probeEnvelope = new BatchSearchOutput(
                    Results: candidateResults,
                    Truncated: true,
                    SpillId: budget.SpillId,
                    TotalLines: budget.TotalLines,
                    TotalBytes: budget.TotalBytes,
                    Hint: spillHint);
                if (Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(probeEnvelope, CompactJsonOptions)) > maxInlineBytes)
                {
                    fittedMatches.RemoveAt(fittedMatches.Count - 1);
                    break;
                }
            }
            trimmedResults.Add(new BatchSearchResultItemDto(item.QueryIndex, fittedMatches, item.MatchCount));
        }

        var truncatedEnvelope = new BatchSearchOutput(
            Results: trimmedResults,
            Truncated: true,
            SpillId: budget.SpillId,
            TotalLines: budget.TotalLines,
            TotalBytes: budget.TotalBytes,
            Hint: spillHint);

        if (requestContext is not null)
        {
            requestContext.AuditRawBytes = Math.Max(envelopeBytes, budget.TotalBytes);
            requestContext.AuditOutputBytes = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(truncatedEnvelope, CompactJsonOptions));
            requestContext.AuditOutputCapBytes = maxInlineBytes;
            requestContext.AuditSpillId = budget.SpillId;
        }

        return Result<BatchSearchOutput>.Success(truncatedEnvelope);
    }
}
