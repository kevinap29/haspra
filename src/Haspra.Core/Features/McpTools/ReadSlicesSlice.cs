using System.Text;
using System.Text.RegularExpressions;
using FluentValidation;
using Haspra.Core.Common;
using Haspra.Core.Data;
using Haspra.Core.Mediator;
using Microsoft.EntityFrameworkCore;

namespace Haspra.Core.Features.McpTools;

public sealed record FileSliceRequest(string Path, int StartLine, int EndLine);

public sealed record ReadSlicesQuery(
    string? Workspace = null,
    IReadOnlyList<FileSliceRequest>? Slices = null,
    string? SpillId = null,
    int? StartLine = null,
    int? EndLine = null)
    : IRequest<Result<ReadSlicesOutput>>, IMcpToolRequest
{
    public string ToolName => "read_slices";
    public string WorkspaceAlias => string.IsNullOrWhiteSpace(SpillId) ? (Workspace ?? string.Empty) : string.Empty;
    public IReadOnlyList<string> TargetRelativePaths =>
        string.IsNullOrWhiteSpace(SpillId) && Slices is not null
            ? Slices.Select(s => s.Path).ToList()
            : [];
}

public sealed record ReadSliceChunkDto(
    string Source,
    int StartLine,
    int EndLine,
    int TotalLines,
    string Content);

public sealed record ReadSlicesOutput(
    IReadOnlyList<ReadSliceChunkDto> Chunks,
    bool Truncated,
    string? SpillId = null,
    int? TotalLines = null,
    int? TotalBytes = null,
    string? Hint = null);

public sealed partial class ReadSlicesQueryValidator : AbstractValidator<ReadSlicesQuery>
{
    [GeneratedRegex("^sp_[0-9]{8}_[a-z0-9]{6,16}$", RegexOptions.Compiled)]
    public static partial Regex SpillIdRegex();

    public ReadSlicesQueryValidator()
    {
        RuleFor(x => x)
            .Must(x => (x.Slices is { Count: > 0 }) ^ !string.IsNullOrWhiteSpace(x.SpillId))
            .WithMessage("Provide either 'slices' OR 'spillId' (mutually exclusive).");

        When(x => !string.IsNullOrWhiteSpace(x.SpillId), () =>
        {
            RuleFor(x => x.SpillId!)
                .Must(id => SpillIdRegex().IsMatch(id))
                .WithMessage("SpillId must match ^sp_[0-9]{8}_[a-z0-9]{6,16}$.");
            RuleFor(x => x.StartLine).GreaterThanOrEqualTo(1).When(x => x.StartLine.HasValue);
            RuleFor(x => x.EndLine)
                .GreaterThanOrEqualTo(x => x.StartLine ?? 1)
                .When(x => x.EndLine.HasValue);
        });

        When(x => x.Slices is { Count: > 0 }, () =>
        {
            RuleFor(x => x.Workspace).NotEmpty().WithMessage("Workspace alias is required when reading file slices.");
            RuleFor(x => x.Slices!.Count).InclusiveBetween(1, 20);
            RuleForEach(x => x.Slices!).ChildRules(s =>
            {
                s.RuleFor(i => i.Path).NotEmpty();
                s.RuleFor(i => i.StartLine).GreaterThanOrEqualTo(1);
                s.RuleFor(i => i.EndLine).GreaterThanOrEqualTo(i => i.StartLine);
            });
        });
    }
}

public sealed class ReadSlicesHandler(
    IDbContextFactory<HaspraDbContext> dbContextFactory,
    IWorkspacePathGuard pathGuard,
    ISpillCacheStore spillCacheStore,
    IOutputRedactor outputRedactor)
    : IRequestHandler<ReadSlicesQuery, Result<ReadSlicesOutput>>
{
    public async Task<Result<ReadSlicesOutput>> HandleAsync(ReadSlicesQuery request, CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(request.SpillId))
        {
            var start = request.StartLine ?? 1;
            var end = request.EndLine ?? (start + 199);
            var spillRes = await spillCacheStore.ReadSpillSliceAsync(request.SpillId, start, end, ct).ConfigureAwait(false);
            if (spillRes.IsFailure)
            {
                return Result<ReadSlicesOutput>.Failure(spillRes.Error!);
            }

            var slice = spillRes.Value!;
            var redacted = outputRedactor.Redact(slice.Content);
            var budget = await spillCacheStore.ApplyBudgetAsync(redacted, ct).ConfigureAwait(false);
            var chunk = new ReadSliceChunkDto(
                Source: $"spill:{slice.SpillId}",
                StartLine: slice.StartLine,
                EndLine: slice.EndLine,
                TotalLines: slice.TotalLines,
                Content: budget.InlineText);

            return Result<ReadSlicesOutput>.Success(new ReadSlicesOutput(
                Chunks: [chunk],
                Truncated: budget.Truncated,
                SpillId: budget.Truncated ? budget.SpillId : null,
                TotalLines: budget.Truncated ? budget.TotalLines : null,
                TotalBytes: budget.Truncated ? budget.TotalBytes : null,
                Hint: budget.Truncated ? "Use read_slices with spillId + startLine/endLine" : null));
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var ws = await db.Workspaces.AsNoTracking().FirstOrDefaultAsync(w => w.Alias == request.Workspace, ct).ConfigureAwait(false);
        if (ws is null)
        {
            return Result<ReadSlicesOutput>.Failure(HaspraErrorCodes.WorkspaceNotFound, 2, $"Workspace '{request.Workspace}' not found.");
        }

        var chunks = new List<ReadSliceChunkDto>();
        var combinedBuilder = new StringBuilder();

        foreach (var sliceReq in request.Slices!)
        {
            var guard = pathGuard.ResolveAndValidatePath(ws.RootPath, sliceReq.Path, allowNonExistentTarget: false);
            if (!guard.IsAllowed)
            {
                return Result<ReadSlicesOutput>.Failure(guard.Error!);
            }

            var fullPath = guard.ResolvedFullPath!;
            if (!File.Exists(fullPath))
            {
                return Result<ReadSlicesOutput>.Failure(HaspraErrorCodes.FileNotFound, 5, $"File not found: '{sliceReq.Path}'.");
            }

            if (await IsBinaryFileAsync(fullPath, ct).ConfigureAwait(false))
            {
                return Result<ReadSlicesOutput>.Failure(
                    HaspraErrorCodes.BinaryFileUnsupported,
                    gate: 2,
                    message: $"Binary file is unsupported: '{sliceReq.Path}'.");
            }

            var allLines = await File.ReadAllLinesAsync(fullPath, ct).ConfigureAwait(false);
            var totalLines = allLines.Length;
            var clampedStart = Math.Clamp(sliceReq.StartLine, 1, Math.Max(1, totalLines));
            var clampedEnd = Math.Clamp(sliceReq.EndLine, clampedStart, Math.Max(1, totalLines));

            var selected = totalLines == 0
                ? string.Empty
                : string.Join("\n", allLines.Skip(clampedStart - 1).Take(clampedEnd - clampedStart + 1));

            var redacted = outputRedactor.Redact(selected);
            chunks.Add(new ReadSliceChunkDto(
                Source: guard.NormalizedRelativePath!,
                StartLine: clampedStart,
                EndLine: clampedEnd,
                TotalLines: totalLines,
                Content: redacted));

            combinedBuilder.AppendLine($"--- {guard.NormalizedRelativePath} ({clampedStart}-{clampedEnd}/{totalLines}) ---");
            combinedBuilder.AppendLine(redacted);
        }

        var fullCombined = combinedBuilder.ToString();
        var totalBudget = await spillCacheStore.ApplyBudgetAsync(fullCombined, ct).ConfigureAwait(false);
        if (!totalBudget.Truncated)
        {
            return Result<ReadSlicesOutput>.Success(new ReadSlicesOutput(chunks, false));
        }

        var truncatedChunk = new ReadSliceChunkDto(
            Source: chunks.Count == 1 ? chunks[0].Source : "combined_slices",
            StartLine: chunks[0].StartLine,
            EndLine: chunks[^1].EndLine,
            TotalLines: totalBudget.TotalLines,
            Content: totalBudget.InlineText);

        return Result<ReadSlicesOutput>.Success(new ReadSlicesOutput(
            Chunks: [truncatedChunk],
            Truncated: true,
            SpillId: totalBudget.SpillId,
            TotalLines: totalBudget.TotalLines,
            TotalBytes: totalBudget.TotalBytes,
            Hint: "Use read_slices with spillId + startLine/endLine"));
    }

    private static async Task<bool> IsBinaryFileAsync(string path, CancellationToken ct)
    {
        var buffer = new byte[8192];
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4096, useAsync: true);
        var read = await fs.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
        for (var i = 0; i < read; i++)
        {
            if (buffer[i] == 0x00)
            {
                return true;
            }
        }
        return false;
    }
}
