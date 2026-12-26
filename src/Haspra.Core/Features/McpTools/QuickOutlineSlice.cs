using System.Text;
using System.Text.Json;
using FluentValidation;
using Haspra.Core.Common;
using Haspra.Core.Data;
using Haspra.Core.Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Haspra.Core.Features.McpTools;

public sealed record QuickOutlineQuery(
    string Workspace,
    IReadOnlyList<string> Paths)
    : IRequest<Result<QuickOutlineOutput>>, IMcpToolRequest
{
    public string ToolName => "quick_outline";
    public string WorkspaceAlias => Workspace;
    public IReadOnlyList<string> TargetRelativePaths => Paths ?? [];
}

public sealed record QuickOutlineOutput(
    IReadOnlyList<OutlineFileDto> Files,
    bool Truncated,
    string? SpillId = null,
    int? TotalLines = null,
    int? TotalBytes = null,
    string? Hint = null);

public sealed class QuickOutlineQueryValidator : AbstractValidator<QuickOutlineQuery>
{
    public QuickOutlineQueryValidator()
    {
        RuleFor(x => x.Workspace).NotEmpty().WithMessage("Workspace alias is required.");
        RuleFor(x => x.Paths)
            .NotNull()
            .Must(p => p.Count is >= 1 and <= 30)
            .WithMessage("Paths must contain between 1 and 30 relative file paths.");
        RuleForEach(x => x.Paths).NotEmpty().WithMessage("Each path must be non-empty.");
    }
}

public sealed class QuickOutlineHandler(
    IDbContextFactory<HaspraDbContext> dbContextFactory,
    IWorkspacePathGuard pathGuard,
    IOutlineExtractor outlineExtractor,
    ISpillCacheStore spillCacheStore,
    IOutputRedactor outputRedactor,
    IOptions<HaspraOptions> options,
    IHaspraRequestContext? requestContext = null)
    : IRequestHandler<QuickOutlineQuery, Result<QuickOutlineOutput>>
{
    private static readonly JsonSerializerOptions CompactJsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly JsonSerializerOptions IndentedJsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public async Task<Result<QuickOutlineOutput>> HandleAsync(QuickOutlineQuery request, CancellationToken ct = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var ws = await db.Workspaces.AsNoTracking().FirstOrDefaultAsync(w => w.Alias == request.Workspace, ct).ConfigureAwait(false);
        if (ws is null)
        {
            return Result<QuickOutlineOutput>.Failure(HaspraErrorCodes.WorkspaceNotFound, 2, $"Workspace '{request.Workspace}' not found.");
        }

        var files = new List<OutlineFileDto>(request.Paths.Count);
        foreach (var relPath in request.Paths)
        {
            var guard = pathGuard.ResolveAndValidatePath(ws.RootPath, relPath, allowNonExistentTarget: false);
            if (!guard.IsAllowed)
            {
                return Result<QuickOutlineOutput>.Failure(guard.Error!);
            }

            if (!File.Exists(guard.ResolvedFullPath!))
            {
                return Result<QuickOutlineOutput>.Failure(
                    HaspraErrorCodes.FileNotFound,
                    gate: 5,
                    message: $"File not found: '{relPath}'.");
            }

            if (await BinaryFileDetector.IsBinaryOrInvalidUtf8Async(guard.ResolvedFullPath!, ct).ConfigureAwait(false))
            {
                return Result<QuickOutlineOutput>.Failure(
                    HaspraErrorCodes.BinaryFileUnsupported,
                    gate: 2,
                    message: $"Binary or non-UTF-8 file is unsupported: '{relPath}'.");
            }

            var outlineRes = await outlineExtractor
                .ExtractOutlineAsync(ws.RootPath, guard.NormalizedRelativePath!, guard.ResolvedFullPath!, ct)
                .ConfigureAwait(false);

            if (outlineRes.IsFailure)
            {
                return Result<QuickOutlineOutput>.Failure(outlineRes.Error!);
            }

            var rawFile = outlineRes.Value!;
            var redactedSymbols = rawFile.Symbols
                .Select(s => new OutlineSymbolDto(outputRedactor.Redact(s.Name), s.Kind, s.StartLine, s.EndLine))
                .ToList();
            files.Add(new OutlineFileDto(outputRedactor.Redact(rawFile.Path), rawFile.Language, redactedSymbols));
        }

        var fullEnvelope = new QuickOutlineOutput(files, false);
        var maxInlineBytes = options.Value.SpillCache.MaxInlineBytes;
        var envelopeBytes = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(fullEnvelope, CompactJsonOptions));
        if (envelopeBytes <= maxInlineBytes)
        {
            if (requestContext is not null)
            {
                requestContext.AuditRawBytes = envelopeBytes;
                requestContext.AuditOutputBytes = envelopeBytes;
                requestContext.AuditOutputCapBytes = maxInlineBytes;
            }

            return Result<QuickOutlineOutput>.Success(fullEnvelope);
        }

        const string spillHint = "Use read_slices with spillId + startLine/endLine";
        var indentedForSpill = outputRedactor.Redact(JsonSerializer.Serialize(files, IndentedJsonOptions));
        var budget = await spillCacheStore.ApplyBudgetAsync(indentedForSpill, ct).ConfigureAwait(false);

        var trimmed = new List<OutlineFileDto>();
        foreach (var file in files)
        {
            trimmed.Add(file);
            var candidateEnvelope = new QuickOutlineOutput(
                Files: trimmed,
                Truncated: true,
                SpillId: budget.SpillId,
                TotalLines: budget.TotalLines,
                TotalBytes: budget.TotalBytes,
                Hint: spillHint);
            if (Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(candidateEnvelope, CompactJsonOptions)) > maxInlineBytes)
            {
                trimmed.RemoveAt(trimmed.Count - 1);
                // If even the first file exceeds budget, trim its symbol list to fit within UTF-8 byte budget
                if (trimmed.Count == 0)
                {
                    var partialSymbols = new List<OutlineSymbolDto>();
                    foreach (var sym in file.Symbols)
                    {
                        partialSymbols.Add(sym);
                        var probeEnvelope = new QuickOutlineOutput(
                            Files: [new OutlineFileDto(file.Path, file.Language, partialSymbols)],
                            Truncated: true,
                            SpillId: budget.SpillId,
                            TotalLines: budget.TotalLines,
                            TotalBytes: budget.TotalBytes,
                            Hint: spillHint);
                        if (Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(probeEnvelope, CompactJsonOptions)) > maxInlineBytes)
                        {
                            partialSymbols.RemoveAt(partialSymbols.Count - 1);
                            break;
                        }
                    }
                    trimmed.Add(new OutlineFileDto(file.Path, file.Language, partialSymbols));
                }
                break;
            }
        }

        var truncatedEnvelope = new QuickOutlineOutput(
            Files: trimmed,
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

        return Result<QuickOutlineOutput>.Success(truncatedEnvelope);
    }
}
