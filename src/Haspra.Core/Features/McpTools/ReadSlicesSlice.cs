using System.Text;
using System.Text.RegularExpressions;
using FluentValidation;
using Haspra.Core.Common;
using Haspra.Core.Data;
using Haspra.Core.Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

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
    IOutputRedactor outputRedactor,
    IOptions<HaspraOptions> options,
    IHaspraRequestContext? requestContext = null)
    : IRequestHandler<ReadSlicesQuery, Result<ReadSlicesOutput>>
{
    public async Task<Result<ReadSlicesOutput>> HandleAsync(ReadSlicesQuery request, CancellationToken ct = default)
    {
        var maxInlineBytes = options.Value.SpillCache.MaxInlineBytes;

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
            var totalBytes = Encoding.UTF8.GetByteCount(redacted);
            var isTruncated = totalBytes > maxInlineBytes;
            // Prevent spill-of-a-spill: truncate inline without creating a new spill file!
            var inlineContent = isTruncated ? spillCacheStore.TruncateInline(redacted) : redacted;

            var chunk = new ReadSliceChunkDto(
                Source: $"spill:{slice.SpillId}",
                StartLine: slice.StartLine,
                EndLine: slice.EndLine,
                TotalLines: slice.TotalLines,
                Content: inlineContent);

            if (requestContext is not null)
            {
                requestContext.AuditIsSpillRead = true;
                requestContext.AuditRawBytes = 0;
                requestContext.AuditOutputBytes = Encoding.UTF8.GetByteCount(inlineContent);
                requestContext.AuditOutputCapBytes = maxInlineBytes;
                requestContext.AuditSpillId = null;
                requestContext.AuditTouchedFiles = [$"spill:{slice.SpillId}"];
            }

            return Result<ReadSlicesOutput>.Success(new ReadSlicesOutput(
                Chunks: [chunk],
                Truncated: isTruncated,
                SpillId: isTruncated ? slice.SpillId : null,
                TotalLines: isTruncated ? slice.TotalLines : null,
                TotalBytes: isTruncated ? totalBytes : null,
                Hint: isTruncated
                    ? "Requested range exceeded 8.8 KB UTF-8 budget; request a smaller startLine..endLine range with the same spillId"
                    : null));
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var ws = await db.Workspaces.AsNoTracking().FirstOrDefaultAsync(w => w.Alias == request.Workspace, ct).ConfigureAwait(false);
        if (ws is null)
        {
            return Result<ReadSlicesOutput>.Failure(HaspraErrorCodes.WorkspaceNotFound, 2, $"Workspace '{request.Workspace}' not found.");
        }

        var maxFileBytes = options.Value.SpillCache.MaxFileBytes;
        var maxTotalCaptureBytes = Math.Max((long)maxInlineBytes + 1, maxFileBytes);
        var remainingCaptureBytes = maxTotalCaptureBytes;
        long combinedBytesEstimate = 0;
        var anySliceCapped = false;

        var chunks = new List<ReadSliceChunkDto>(request.Slices!.Count);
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

            if (await BinaryFileDetector.IsBinaryOrInvalidUtf8Async(fullPath, ct).ConfigureAwait(false))
            {
                return Result<ReadSlicesOutput>.Failure(
                    HaspraErrorCodes.BinaryFileUnsupported,
                    gate: 2,
                    message: $"Binary or non-UTF-8 file is unsupported: '{sliceReq.Path}'.");
            }

            if (remainingCaptureBytes <= 0)
            {
                anySliceCapped = true;
                chunks.Add(new ReadSliceChunkDto(
                    Source: guard.NormalizedRelativePath!,
                    StartLine: sliceReq.StartLine,
                    EndLine: sliceReq.StartLine,
                    TotalLines: 0,
                    Content: string.Empty));
                continue;
            }

            var (selected, clampedStart, clampedEnd, totalLines, _, truncatedByBudget) =
                await ReadLineRangeStreamingAsync(fullPath, sliceReq.StartLine, sliceReq.EndLine, remainingCaptureBytes, ct)
                    .ConfigureAwait(false);

            anySliceCapped |= truncatedByBudget;

            var redacted = outputRedactor.Redact(selected);
            var header = outputRedactor.Redact($"--- {guard.NormalizedRelativePath} ({clampedStart}-{clampedEnd}/{totalLines}) ---\n");
            var entryBytes = (long)Encoding.UTF8.GetByteCount(header) + Encoding.UTF8.GetByteCount(redacted) + 1;

            remainingCaptureBytes = Math.Max(0, remainingCaptureBytes - entryBytes);
            combinedBytesEstimate += entryBytes;

            chunks.Add(new ReadSliceChunkDto(
                Source: guard.NormalizedRelativePath!,
                StartLine: clampedStart,
                EndLine: clampedEnd,
                TotalLines: totalLines,
                Content: combinedBytesEstimate <= maxInlineBytes && !anySliceCapped ? redacted : string.Empty));

            combinedBuilder.Append(header);
            combinedBuilder.Append(redacted);
            combinedBuilder.Append('\n');
        }

        var fullCombined = combinedBuilder.ToString();
        var totalBudget = await spillCacheStore.ApplyBudgetAsync(fullCombined, ct).ConfigureAwait(false);
        if (requestContext is not null)
        {
            requestContext.AuditRawBytes = totalBudget.TotalBytes;
            requestContext.AuditOutputBytes = Encoding.UTF8.GetByteCount(totalBudget.InlineText);
            requestContext.AuditOutputCapBytes = maxInlineBytes;
            requestContext.AuditSpillId = totalBudget.Truncated ? totalBudget.SpillId : null;
        }

        if (!totalBudget.Truncated)
        {
            if (anySliceCapped)
            {
                var cappedChunk = new ReadSliceChunkDto(
                    Source: chunks.Count == 1 ? chunks[0].Source : "combined_slices",
                    StartLine: chunks[0].StartLine,
                    EndLine: chunks[^1].EndLine,
                    TotalLines: totalBudget.TotalLines,
                    Content: totalBudget.InlineText);

                return Result<ReadSlicesOutput>.Success(new ReadSlicesOutput(
                    Chunks: [cappedChunk],
                    Truncated: true,
                    SpillId: null,
                    TotalLines: totalBudget.TotalLines,
                    TotalBytes: totalBudget.TotalBytes,
                    Hint: "Requested slice exceeded SpillCache.MaxFileBytes capture budget and was truncated."));
            }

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

    internal static async Task<(string Content, int ClampedStart, int ClampedEnd, int TotalLines, long CapturedBytes, bool TruncatedByBudget)> ReadLineRangeStreamingAsync(
        string fullPath,
        int startLine,
        int endLine,
        long maxCaptureBytes,
        CancellationToken ct)
    {
        var contentBuilder = new StringBuilder();
        var buffer = new char[4096];

        var completedLines = 0;
        var currentLine = 1;
        var hasCharsInCurrentLine = false;
        var pendingCr = false;
        char? pendingHighSurrogate = null;

        var currentLineStartedInOutput = false;
        var selectedLinesStarted = 0;
        var lastSelectedLineNumber = 0;
        long capturedBytes = 0;
        var truncatedByBudget = false;
        var sawStartOfNextUnwrittenLine = false;

        bool TryEnsureSelectedLineStarted()
        {
            if (currentLineStartedInOutput)
            {
                return true;
            }

            if (selectedLinesStarted > 0)
            {
                if (capturedBytes + 1 > maxCaptureBytes)
                {
                    truncatedByBudget = true;
                    sawStartOfNextUnwrittenLine = true;
                    return false;
                }

                contentBuilder.Append('\n');
                capturedBytes += 1;
            }

            currentLineStartedInOutput = true;
            selectedLinesStarted++;
            lastSelectedLineNumber = currentLine;
            return true;
        }

        bool TryProcessScalar(char highOrBmp, char? lowSurrogate, int utf8Bytes)
        {
            pendingCr = false;

            if (currentLine >= startLine && currentLine <= endLine)
            {
                var sepBytes = !currentLineStartedInOutput && selectedLinesStarted > 0 ? 1 : 0;
                if (capturedBytes + sepBytes + utf8Bytes > maxCaptureBytes)
                {
                    truncatedByBudget = true;
                    sawStartOfNextUnwrittenLine = true;
                    return false;
                }

                if (!TryEnsureSelectedLineStarted())
                {
                    return false;
                }

                contentBuilder.Append(highOrBmp);
                if (lowSurrogate.HasValue)
                {
                    contentBuilder.Append(lowSurrogate.Value);
                }

                capturedBytes += utf8Bytes;
            }

            hasCharsInCurrentLine = true;
            return true;
        }

        bool TryProcessLineTerminator(bool isCr)
        {
            if (currentLine >= startLine && currentLine <= endLine)
            {
                if (!TryEnsureSelectedLineStarted())
                {
                    return false;
                }
            }

            completedLines++;
            currentLine++;
            hasCharsInCurrentLine = false;
            currentLineStartedInOutput = false;
            pendingCr = isCr;
            return true;
        }

        await using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 8192, useAsync: true);
        using var reader = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);

        while (!truncatedByBudget)
        {
            ct.ThrowIfCancellationRequested();
            var read = await reader.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
            if (read == 0)
            {
                if (pendingHighSurrogate.HasValue)
                {
                    var lone = pendingHighSurrogate.Value;
                    pendingHighSurrogate = null;
                    TryProcessScalar(lone, null, 3);
                }
                break;
            }

            var i = 0;
            if (pendingHighSurrogate.HasValue)
            {
                var high = pendingHighSurrogate.Value;
                pendingHighSurrogate = null;

                if (char.IsLowSurrogate(buffer[0]))
                {
                    var low = buffer[0];
                    i = 1;
                    if (!TryProcessScalar(high, low, 4))
                    {
                        break;
                    }
                }
                else
                {
                    if (!TryProcessScalar(high, null, 3))
                    {
                        break;
                    }
                }
            }

            for (; i < read; i++)
            {
                var ch = buffer[i];

                if (char.IsHighSurrogate(ch))
                {
                    if (i + 1 < read)
                    {
                        if (char.IsLowSurrogate(buffer[i + 1]))
                        {
                            if (!TryProcessScalar(ch, buffer[i + 1], 4))
                            {
                                break;
                            }
                            i++;
                            continue;
                        }
                    }
                    else
                    {
                        if (currentLine >= startLine && currentLine <= endLine)
                        {
                            var sepBytes = !currentLineStartedInOutput && selectedLinesStarted > 0 ? 1 : 0;
                            if (capturedBytes + sepBytes + 4 > maxCaptureBytes)
                            {
                                truncatedByBudget = true;
                                sawStartOfNextUnwrittenLine = true;
                                break;
                            }
                        }

                        pendingHighSurrogate = ch;
                        continue;
                    }
                }

                if (ch == '\r')
                {
                    if (!TryProcessLineTerminator(isCr: true))
                    {
                        break;
                    }
                    continue;
                }

                if (ch == '\n')
                {
                    if (pendingCr)
                    {
                        pendingCr = false;
                        continue;
                    }

                    if (!TryProcessLineTerminator(isCr: false))
                    {
                        break;
                    }
                    continue;
                }

                var charBytes = ch <= 0x7F ? 1 : (ch <= 0x7FF ? 2 : 3);
                if (!TryProcessScalar(ch, null, charBytes))
                {
                    break;
                }
            }
        }

        var totalLines = completedLines + (hasCharsInCurrentLine ? 1 : 0);
        if (truncatedByBudget && sawStartOfNextUnwrittenLine)
        {
            totalLines = Math.Max(totalLines, currentLine);
        }

        if (totalLines == 0)
        {
            return (string.Empty, 1, 1, 0, 0, false);
        }

        var clampedStart = Math.Clamp(startLine, 1, totalLines);
        var clampedEnd = truncatedByBudget
            ? Math.Clamp(lastSelectedLineNumber > 0 ? lastSelectedLineNumber : currentLine, clampedStart, totalLines)
            : Math.Clamp(endLine, clampedStart, totalLines);

        return (contentBuilder.ToString(), clampedStart, clampedEnd, totalLines, capturedBytes, truncatedByBudget);
    }
}
