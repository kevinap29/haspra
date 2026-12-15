using System.Text.Json;
using FluentValidation;
using Haspra.Core.Common;
using Haspra.Core.Data;
using Haspra.Core.Mediator;
using Microsoft.EntityFrameworkCore;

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
    IOutputRedactor outputRedactor)
    : IRequestHandler<QuickOutlineQuery, Result<QuickOutlineOutput>>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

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

            var outlineRes = await outlineExtractor
                .ExtractOutlineAsync(ws.RootPath, guard.NormalizedRelativePath!, guard.ResolvedFullPath!, ct)
                .ConfigureAwait(false);

            if (outlineRes.IsFailure)
            {
                return Result<QuickOutlineOutput>.Failure(outlineRes.Error!);
            }

            files.Add(outlineRes.Value!);
        }

        var serialized = outputRedactor.Redact(JsonSerializer.Serialize(files, JsonOptions));
        var budget = await spillCacheStore.ApplyBudgetAsync(serialized, ct).ConfigureAwait(false);

        if (!budget.Truncated)
        {
            return Result<QuickOutlineOutput>.Success(new QuickOutlineOutput(files, false));
        }

        var trimmed = new List<OutlineFileDto>();
        var approxUsed = 0;
        var maxChars = Math.Max(512, budget.InlineText.Length - 256);
        foreach (var file in files)
        {
            var chunkLen = JsonSerializer.Serialize(file, JsonOptions).Length;
            if (approxUsed + chunkLen > maxChars && trimmed.Count > 0)
            {
                break;
            }
            trimmed.Add(file);
            approxUsed += chunkLen;
        }

        return Result<QuickOutlineOutput>.Success(new QuickOutlineOutput(
            Files: trimmed,
            Truncated: true,
            SpillId: budget.SpillId,
            TotalLines: budget.TotalLines,
            TotalBytes: budget.TotalBytes,
            Hint: "Use read_slices with spillId + startLine/endLine"));
    }
}
