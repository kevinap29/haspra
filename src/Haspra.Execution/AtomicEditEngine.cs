using System.Collections.Concurrent;
using System.ComponentModel;
using System.Security.Cryptography;
using System.Text;
using Haspra.Core.Common;
using Microsoft.Extensions.Logging;

namespace Haspra.Execution;

public sealed class AtomicEditEngine(
    IWorkspacePathGuard pathGuard,
    ISpillCacheStore spillCacheStore,
    IOutputRedactor outputRedactor,
    ILogger<AtomicEditEngine> logger) : IAtomicEditEngine
{
    public const int MaxFilesPerBatch = 50;
    public const int MaxHunksPerFile = 50;
    public const int MaxEditFileBytes = 2 * 1024 * 1024;
    public const string AbsentBaseHash = "sha256:absent";
    private const int MoveMaxAttempts = 8;

    private static readonly StringComparer PathDedupComparer =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;

    private readonly ConcurrentDictionary<string, SemaphoreSlim> _workspaceLocks = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Internal test hook invoked immediately before committing each file in Gate 5.
    /// Allows deterministic mid-batch I/O failure simulation for rollback testing.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public Func<string, int, Task>? BeforeCommitFileHook { get; set; }

    public async Task<Result<PreparedEditPlan>> PrepareAsync(
        string workspaceRootPath,
        IReadOnlyList<EditFileOperationSpec> edits,
        CancellationToken ct = default)
    {
        if (edits is null || edits.Count == 0)
        {
            return Result<PreparedEditPlan>.Failure(
                HaspraErrorCodes.ValidationFailed,
                1,
                "At least one edit operation is required.");
        }

        if (edits.Count > MaxFilesPerBatch)
        {
            return Result<PreparedEditPlan>.Failure(
                HaspraErrorCodes.ValidationFailed,
                1,
                $"Edit batch exceeds maximum of {MaxFilesPerBatch} files (received {edits.Count}).");
        }

        var rootCheck = pathGuard.ValidateWorkspaceRootPath(workspaceRootPath);
        if (!rootCheck.IsAllowed)
        {
            return Result<PreparedEditPlan>.Failure(rootCheck.Error!);
        }

        var seenFullPaths = new HashSet<string>(PathDedupComparer);
        var preparedFiles = new List<PreparedEditFilePlan>(edits.Count);
        var payloadFiles = new List<PreparedEditFileDto>(edits.Count);
        var combinedDiff = new StringBuilder();

        foreach (var edit in edits)
        {
            ct.ThrowIfCancellationRequested();

            var op = (edit.Op ?? string.Empty).Trim().ToLowerInvariant();
            if (op is not ("edit" or "create" or "overwrite" or "delete"))
            {
                return Result<PreparedEditPlan>.Failure(
                    HaspraErrorCodes.ValidationFailed,
                    1,
                    $"Unsupported edit op '{edit.Op}'. Allowed: edit, create, overwrite, delete.");
            }

            var pathCheck = pathGuard.ResolveAndValidatePath(
                workspaceRootPath,
                edit.Path,
                allowNonExistentTarget: true);
            if (!pathCheck.IsAllowed)
            {
                return Result<PreparedEditPlan>.Failure(pathCheck.Error!);
            }

            var fullPath = pathCheck.ResolvedFullPath!;
            var relPath = pathCheck.NormalizedRelativePath!;

            if (!seenFullPaths.Add(fullPath))
            {
                return Result<PreparedEditPlan>.Failure(
                    HaspraErrorCodes.ValidationFailed,
                    1,
                    $"Duplicate file path in edit batch: '{relPath}'.");
            }

            var filePlanResult = op switch
            {
                "create" => PrepareCreate(relPath, fullPath, edit),
                "overwrite" => await PrepareOverwriteAsync(relPath, fullPath, edit, ct).ConfigureAwait(false),
                "delete" => await PrepareDeleteAsync(relPath, fullPath, ct).ConfigureAwait(false),
                "edit" => await PrepareEditAsync(relPath, fullPath, edit, ct).ConfigureAwait(false),
                _ => Result<PreparedEditFilePlan>.Failure(HaspraErrorCodes.ValidationFailed, 1, $"Unsupported op '{op}'.")
            };

            if (filePlanResult.IsFailure)
            {
                return Result<PreparedEditPlan>.Failure(filePlanResult.Error!);
            }

            var plan = filePlanResult.Value!;
            preparedFiles.Add(plan);

            var redactedDiffLines = plan.DiffLines?.
                Select(l => l with { Text = outputRedactor.Redact(l.Text) })
                .ToList();
            var redactedDeletePreview = plan.DeletePreviewLines?.
                Select(outputRedactor.Redact)
                .ToList();

            var opUpper = plan.Op.ToUpperInvariant();
            payloadFiles.Add(new PreparedEditFileDto(
                Path: plan.RelativePath,
                Op: opUpper,
                Encoding: plan.HadUtf8Bom ? "UTF-8 BOM" : "UTF-8",
                LineEnding: plan.LineEnding,
                BaseFileHash: plan.BaseFileHash,
                SizeBytes: plan.NewContentBytes?.LongLength ?? plan.OriginalSizeBytes,
                HunkCount: plan.HunkCount,
                Additions: plan.Additions,
                Deletions: plan.Deletions,
                DiffLines: redactedDiffLines,
                DeletePreviewLines: redactedDeletePreview));

            AppendUnifiedDiffText(combinedDiff, plan);
        }

        var dominantOp = ComputeDominantOp(preparedFiles);
        var totalAdditions = preparedFiles.Sum(f => f.Additions);
        var totalDeletions = preparedFiles.Sum(f => f.Deletions);
        var rawCombinedDiff = combinedDiff.ToString();
        var diffPreview = spillCacheStore.TruncateInline(outputRedactor.Redact(rawCombinedDiff));

        // Write-time pre-disk Anti-Slop scan (in-memory, zero LLM calls, redacted snippets)
        var antiSlopReport = DiffAntiSlopScanner.ScanDiffText(rawCombinedDiff, isGitRepository: true);
        IReadOnlyList<AntiSlopFindingDto>? antiSlopFindings = antiSlopReport.Findings.Count > 0
            ? antiSlopReport.Findings
                .Take(25)
                .Select(f => new AntiSlopFindingDto(
                    Severity: f.Severity,
                    Rule: f.Rule,
                    FilePath: f.FilePath,
                    LineNumber: f.LineNumber,
                    Snippet: outputRedactor.Redact(f.Snippet)))
                .ToList()
            : null;
        var hasAntiSlopDefects = antiSlopReport.ErrorCount > 0;

        var approvalPayload = new EditApprovalPayloadDto(
            DominantOp: dominantOp,
            TotalAdditions: totalAdditions,
            TotalDeletions: totalDeletions,
            AtomicPreCheckOk: true,
            Files: payloadFiles,
            AntiSlopFindings: antiSlopFindings,
            HasAntiSlopDefects: hasAntiSlopDefects);

        return Result<PreparedEditPlan>.Success(new PreparedEditPlan(
            ApprovalPayload: approvalPayload,
            DiffPreview: diffPreview,
            Files: preparedFiles));
    }

    public async Task<Result<AtomicEditCommitResult>> CommitAsync(
        string workspaceAlias,
        string workspaceRootPath,
        PreparedEditPlan plan,
        CancellationToken ct = default)
    {
        var lockKey = string.IsNullOrWhiteSpace(workspaceAlias) ? workspaceRootPath : workspaceAlias;
        var workspaceLock = _workspaceLocks.GetOrAdd(lockKey, _ => new SemaphoreSlim(1, 1));
        await workspaceLock.WaitAsync(ct).ConfigureAwait(false);

        try
        {
            // Phase 1: Re-verify Gate 2 PathGuard and TOCTOU BaseFileHash for EVERY file before mutating disk
            var verifiedTargets = new List<(PreparedEditFilePlan Plan, string FullPath)>(plan.Files.Count);
            foreach (var file in plan.Files)
            {
                ct.ThrowIfCancellationRequested();

                var guard = pathGuard.ResolveAndValidatePath(
                    workspaceRootPath,
                    file.RelativePath,
                    allowNonExistentTarget: true);
                if (!guard.IsAllowed)
                {
                    return Result<AtomicEditCommitResult>.Failure(guard.Error!);
                }

                var fullPath = guard.ResolvedFullPath!;
                if (file.Op == "delete" && Directory.Exists(fullPath))
                {
                    return Result<AtomicEditCommitResult>.Failure(
                        HaspraErrorCodes.DirectoryDeleteForbidden,
                        2,
                        $"Cannot delete directory '{file.RelativePath}'.");
                }

                if (string.Equals(file.BaseFileHash, AbsentBaseHash, StringComparison.Ordinal))
                {
                    if (File.Exists(fullPath) || Directory.Exists(fullPath))
                    {
                        return Result<AtomicEditCommitResult>.Failure(
                            HaspraErrorCodes.ConflictModifiedOnDisk,
                            5,
                            $"TOCTOU conflict: '{file.RelativePath}' was created on disk while waiting for approval.",
                            retryable: true);
                    }
                }
                else
                {
                    if (!File.Exists(fullPath))
                    {
                        return Result<AtomicEditCommitResult>.Failure(
                            HaspraErrorCodes.ConflictModifiedOnDisk,
                            5,
                            $"TOCTOU conflict: '{file.RelativePath}' was removed from disk while waiting for approval.",
                            retryable: true);
                    }

                    var (exceededLimit, currentHash) = await ComputeBoundedFileSha256Async(fullPath, MaxEditFileBytes, ct).ConfigureAwait(false);
                    if (exceededLimit)
                    {
                        return Result<AtomicEditCommitResult>.Failure(
                            HaspraErrorCodes.ConflictModifiedOnDisk,
                            5,
                            $"TOCTOU conflict: '{file.RelativePath}' exceeds MaxEditFileBytes ({MaxEditFileBytes} bytes) on disk while waiting for approval.",
                            retryable: true);
                    }

                    if (!string.Equals(currentHash, file.BaseFileHash, StringComparison.Ordinal))
                    {
                        return Result<AtomicEditCommitResult>.Failure(
                            HaspraErrorCodes.ConflictModifiedOnDisk,
                            5,
                            $"TOCTOU conflict: '{file.RelativePath}' was modified on disk (expected {file.BaseFileHash}, found {currentHash}).",
                            retryable: true);
                    }
                }

                verifiedTargets.Add((file, fullPath));
            }

            // Phase 2: Stage temp files & backups in target directories, then commit with journaled rollback
            var staged = new List<StagedCommitEntry>(verifiedTargets.Count);
            var committed = new List<StagedCommitEntry>(verifiedTargets.Count);
            var activeFilePath = string.Empty;

            try
            {
                foreach (var (file, fullPath) in verifiedTargets)
                {
                    activeFilePath = file.RelativePath;
                    var parentDir = Path.GetDirectoryName(fullPath);
                    if (!string.IsNullOrWhiteSpace(parentDir) && !Directory.Exists(parentDir))
                    {
                        Directory.CreateDirectory(parentDir);
                        // Re-check symlink safety after parent dir creation
                        var recheck = pathGuard.ResolveAndValidatePath(
                            workspaceRootPath,
                            file.RelativePath,
                            allowNonExistentTarget: true);
                        if (!recheck.IsAllowed)
                        {
                            return Result<AtomicEditCommitResult>.Failure(recheck.Error!);
                        }
                    }

                    string? backupPath = null;
                    if (!string.Equals(file.BaseFileHash, AbsentBaseHash, StringComparison.Ordinal))
                    {
                        backupPath = $"{fullPath}.haspra.{Guid.NewGuid():N}.bak";
                        File.Copy(fullPath, backupPath, overwrite: true);
                    }

                    string? tempPath = null;
                    if (file.Op != "delete")
                    {
                        tempPath = $"{fullPath}.haspra.{Guid.NewGuid():N}.tmp";
                        await File.WriteAllBytesAsync(tempPath, file.NewContentBytes!, ct).ConfigureAwait(false);
                    }

                    staged.Add(new StagedCommitEntry(file, fullPath, tempPath, backupPath));
                }

                for (var idx = 0; idx < staged.Count; idx++)
                {
                    var entry = staged[idx];
                    activeFilePath = entry.Plan.RelativePath;

                    if (BeforeCommitFileHook is not null)
                    {
                        await BeforeCommitFileHook(entry.Plan.RelativePath, idx).ConfigureAwait(false);
                    }

                    if (entry.Plan.Op == "delete")
                    {
                        File.Delete(entry.FullPath);
                    }
                    else
                    {
                        await MoveOverwriteWithRetryAsync(entry.TempPath!, entry.FullPath, ct).ConfigureAwait(false);
                    }

                    committed.Add(entry);
                }

                var appliedFiles = staged.Select(s => new AppliedEditFileResult(
                    Path: s.Plan.RelativePath,
                    Op: s.Plan.Op,
                    Additions: s.Plan.Additions,
                    Deletions: s.Plan.Deletions,
                    NewFileHash: s.Plan.Op == "delete" ? null : ComputeSha256Hash(s.Plan.NewContentBytes!)))
                    .ToList();

                return Result<AtomicEditCommitResult>.Success(new AtomicEditCommitResult(appliedFiles));
            }
        catch (OperationCanceledException)
        {
            if (committed.Count > 0)
            {
                logger.LogWarning("Atomic commit cancelled on '{FilePath}'. Executing journaled rollback for {Count} committed file(s).",
                    activeFilePath, committed.Count);
                await RollbackCommittedAsync(committed).ConfigureAwait(false);
            }

            throw;
        }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                var baseEx = ex.GetBaseException();
                var safeMessage = outputRedactor.Redact(baseEx.Message);
                logger.LogError(
                    "Atomic commit failed on '{FilePath}' ({ExceptionType}): {SafeMessage}. Executing journaled rollback for {Count} committed file(s).",
                    activeFilePath,
                    baseEx.GetType().Name,
                    safeMessage,
                    committed.Count);
                await RollbackCommittedAsync(committed).ConfigureAwait(false);
                return Result<AtomicEditCommitResult>.Failure(
                    HaspraErrorCodes.AtomicCommitFailed,
                    5,
                    $"Atomic commit failed on '{activeFilePath}': {safeMessage}. Best-effort rollback completed for {committed.Count} prior file(s).",
                    retryable: true);
            }
            finally
            {
                CleanupTempFiles(staged);
            }
        }
        finally
        {
            workspaceLock.Release();
        }
    }

    private Result<PreparedEditFilePlan> PrepareCreate(string relPath, string fullPath, EditFileOperationSpec edit)
    {
        if (File.Exists(fullPath) || Directory.Exists(fullPath))
        {
            return Result<PreparedEditFilePlan>.Failure(
                HaspraErrorCodes.FileAlreadyExists,
                4,
                $"File or directory already exists: '{relPath}'. Use op='overwrite' to replace.");
        }

        if (edit.Content is null)
        {
            return Result<PreparedEditFilePlan>.Failure(
                HaspraErrorCodes.ValidationFailed,
                1,
                $"Edit op 'create' requires non-null 'content' for '{relPath}'.");
        }

        if (edit.Content.Contains('\0'))
        {
            return Result<PreparedEditFilePlan>.Failure(
                HaspraErrorCodes.BinaryFileUnsupported,
                5,
                $"Content for '{relPath}' contains NUL bytes and cannot be written as UTF-8 text.");
        }

        var lineEnding = edit.Content.Contains("\r\n", StringComparison.Ordinal) ? "CRLF" : "LF";
        var normalizedNew = edit.Content.Replace("\r\n", "\n");
        var finalText = lineEnding == "CRLF" ? normalizedNew.Replace("\n", "\r\n") : normalizedNew;
        var newBytes = EncodeUtf8Bytes(finalText, emitBom: false);

        if (newBytes.Length > MaxEditFileBytes)
        {
            return Result<PreparedEditFilePlan>.Failure(
                HaspraErrorCodes.PayloadTooLarge,
                5,
                $"Content for '{relPath}' exceeds MaxEditFileBytes ({MaxEditFileBytes} bytes).");
        }

        var (diffLines, additions, deletions) = ComputeUnifiedDiff(string.Empty, normalizedNew, isNewFile: true, isDelete: false);

        return Result<PreparedEditFilePlan>.Success(new PreparedEditFilePlan(
            RelativePath: relPath,
            ResolvedFullPath: fullPath,
            Op: "create",
            BaseFileHash: AbsentBaseHash,
            HadUtf8Bom: false,
            LineEnding: lineEnding,
            NewContentBytes: newBytes,
            OriginalSizeBytes: null,
            HunkCount: diffLines.Count(l => l.Type == "hunk"),
            Additions: additions,
            Deletions: deletions,
            DiffLines: diffLines,
            DeletePreviewLines: null));
    }

    private async Task<Result<PreparedEditFilePlan>> PrepareOverwriteAsync(
        string relPath,
        string fullPath,
        EditFileOperationSpec edit,
        CancellationToken ct)
    {
        if (Directory.Exists(fullPath))
        {
            return Result<PreparedEditFilePlan>.Failure(
                HaspraErrorCodes.ValidationFailed,
                2,
                $"Cannot overwrite directory '{relPath}'.");
        }

        if (edit.Content is null)
        {
            return Result<PreparedEditFilePlan>.Failure(
                HaspraErrorCodes.ValidationFailed,
                1,
                $"Edit op 'overwrite' requires non-null 'content' for '{relPath}'.");
        }

        if (edit.Content.Contains('\0'))
        {
            return Result<PreparedEditFilePlan>.Failure(
                HaspraErrorCodes.BinaryFileUnsupported,
                5,
                $"Content for '{relPath}' contains NUL bytes and cannot be written as UTF-8 text.");
        }

        var hadBom = false;
        var lineEnding = edit.Content.Contains("\r\n", StringComparison.Ordinal) ? "CRLF" : "LF";
        var baseHash = AbsentBaseHash;
        string origNormalized = string.Empty;
        long? origSize = null;
        var isNewFile = true;

        if (File.Exists(fullPath))
        {
            isNewFile = false;
            var readRes = await ReadUtf8FileForEditAsync(relPath, fullPath, ct).ConfigureAwait(false);
            if (readRes.IsFailure) return Result<PreparedEditFilePlan>.Failure(readRes.Error!);

            var existing = readRes.Value!;
            hadBom = existing.HadBom;
            lineEnding = existing.LineEnding;
            baseHash = existing.BaseHash;
            origNormalized = existing.NormalizedText;
            origSize = existing.OriginalSizeBytes;
        }

        var newNormalized = edit.Content.Replace("\r\n", "\n");
        var finalText = lineEnding == "CRLF" ? newNormalized.Replace("\n", "\r\n") : newNormalized;
        var newBytes = EncodeUtf8Bytes(finalText, emitBom: hadBom);

        if (newBytes.Length > MaxEditFileBytes)
        {
            return Result<PreparedEditFilePlan>.Failure(
                HaspraErrorCodes.PayloadTooLarge,
                5,
                $"Content for '{relPath}' exceeds MaxEditFileBytes ({MaxEditFileBytes} bytes).");
        }

        var (diffLines, additions, deletions) = ComputeUnifiedDiff(origNormalized, newNormalized, isNewFile: isNewFile, isDelete: false);

        return Result<PreparedEditFilePlan>.Success(new PreparedEditFilePlan(
            RelativePath: relPath,
            ResolvedFullPath: fullPath,
            Op: "overwrite",
            BaseFileHash: baseHash,
            HadUtf8Bom: hadBom,
            LineEnding: lineEnding,
            NewContentBytes: newBytes,
            OriginalSizeBytes: origSize,
            HunkCount: diffLines.Count(l => l.Type == "hunk"),
            Additions: additions,
            Deletions: deletions,
            DiffLines: diffLines,
            DeletePreviewLines: null));
    }

    private async Task<Result<PreparedEditFilePlan>> PrepareDeleteAsync(
        string relPath,
        string fullPath,
        CancellationToken ct)
    {
        if (Directory.Exists(fullPath))
        {
            return Result<PreparedEditFilePlan>.Failure(
                HaspraErrorCodes.DirectoryDeleteForbidden,
                2,
                $"Deleting directories is forbidden: '{relPath}'. Only individual files may be deleted.");
        }

        if (!File.Exists(fullPath))
        {
            return Result<PreparedEditFilePlan>.Failure(
                HaspraErrorCodes.FileNotFound,
                4,
                $"Cannot delete non-existent file: '{relPath}'.");
        }

        var readRes = await ReadUtf8FileForEditAsync(relPath, fullPath, ct).ConfigureAwait(false);
        if (readRes.IsFailure) return Result<PreparedEditFilePlan>.Failure(readRes.Error!);

        var existing = readRes.Value!;
        var lines = SplitLines(existing.NormalizedText);
        var previewLines = lines.Take(10).ToList();
        var (diffLines, additions, deletions) = ComputeUnifiedDiff(existing.NormalizedText, string.Empty, isNewFile: false, isDelete: true);

        return Result<PreparedEditFilePlan>.Success(new PreparedEditFilePlan(
            RelativePath: relPath,
            ResolvedFullPath: fullPath,
            Op: "delete",
            BaseFileHash: existing.BaseHash,
            HadUtf8Bom: existing.HadBom,
            LineEnding: existing.LineEnding,
            NewContentBytes: null,
            OriginalSizeBytes: existing.OriginalSizeBytes,
            HunkCount: diffLines.Count(l => l.Type == "hunk"),
            Additions: additions,
            Deletions: deletions,
            DiffLines: diffLines,
            DeletePreviewLines: previewLines));
    }

    private async Task<Result<PreparedEditFilePlan>> PrepareEditAsync(
        string relPath,
        string fullPath,
        EditFileOperationSpec edit,
        CancellationToken ct)
    {
        if (Directory.Exists(fullPath) || !File.Exists(fullPath))
        {
            return Result<PreparedEditFilePlan>.Failure(
                HaspraErrorCodes.FileNotFound,
                4,
                $"Target file not found for edit: '{relPath}'.");
        }

        if (edit.Hunks is null || edit.Hunks.Count == 0)
        {
            return Result<PreparedEditFilePlan>.Failure(
                HaspraErrorCodes.ValidationFailed,
                1,
                $"Edit op 'edit' requires at least one hunk for '{relPath}'.");
        }

        if (edit.Hunks.Count > MaxHunksPerFile)
        {
            return Result<PreparedEditFilePlan>.Failure(
                HaspraErrorCodes.ValidationFailed,
                1,
                $"File '{relPath}' exceeds maximum of {MaxHunksPerFile} hunks (received {edit.Hunks.Count}).");
        }

        var readRes = await ReadUtf8FileForEditAsync(relPath, fullPath, ct).ConfigureAwait(false);
        if (readRes.IsFailure) return Result<PreparedEditFilePlan>.Failure(readRes.Error!);

        var existing = readRes.Value!;
        var origNormalized = existing.NormalizedText;
        var lineOffsets = ComputeLineOffsets(origNormalized);

        var spans = new List<ReplacementSpan>();

        for (var hIdx = 0; hIdx < edit.Hunks.Count; hIdx++)
        {
            var hunk = edit.Hunks[hIdx];
            if (string.IsNullOrEmpty(hunk.Target))
            {
                return Result<PreparedEditFilePlan>.Failure(
                    HaspraErrorCodes.ValidationFailed,
                    1,
                    $"Hunk #{hIdx + 1} for '{relPath}' has an empty target.");
            }

            if (hunk.Replacement is null)
            {
                return Result<PreparedEditFilePlan>.Failure(
                    HaspraErrorCodes.ValidationFailed,
                    1,
                    $"Hunk #{hIdx + 1} for '{relPath}' has a null replacement.");
            }

            if (hunk.Target.Contains('\0') || hunk.Replacement.Contains('\0'))
            {
                return Result<PreparedEditFilePlan>.Failure(
                    HaspraErrorCodes.BinaryFileUnsupported,
                    5,
                    $"Hunk #{hIdx + 1} for '{relPath}' contains NUL bytes.");
            }

            if ((hunk.StartLine.HasValue && hunk.StartLine.Value < 1) ||
                (hunk.EndLine.HasValue && hunk.EndLine.Value < 1) ||
                (hunk.StartLine.HasValue && hunk.EndLine.HasValue && hunk.EndLine.Value < hunk.StartLine.Value))
            {
                return Result<PreparedEditFilePlan>.Failure(
                    HaspraErrorCodes.ValidationFailed,
                    1,
                    $"Hunk #{hIdx + 1} for '{relPath}' has invalid 1-based line bounds ({hunk.StartLine}..{hunk.EndLine}).");
            }

            var targetNorm = hunk.Target.Replace("\r\n", "\n");
            var replNorm = hunk.Replacement.Replace("\r\n", "\n");

            var windowStart = 0;
            var windowEnd = origNormalized.Length;

            if (hunk.StartLine.HasValue || hunk.EndLine.HasValue)
            {
                var totalLines = lineOffsets.Count;
                var startLine = hunk.StartLine ?? 1;
                if (startLine > totalLines)
                {
                    return Result<PreparedEditFilePlan>.Failure(
                        HaspraErrorCodes.HunkTargetNotFound,
                        4,
                        $"Hunk #{hIdx + 1} startLine ({startLine}) exceeds file line count ({totalLines}) in '{relPath}'.");
                }

                var endLine = Math.Min(hunk.EndLine ?? totalLines, totalLines);
                windowStart = lineOffsets[startLine - 1].Start;
                windowEnd = lineOffsets[endLine - 1].End;
            }

            var matches = FindMatchOffsets(origNormalized, targetNorm, windowStart, windowEnd, hunk.ReplaceAll);
            if (matches.Count == 0)
            {
                return Result<PreparedEditFilePlan>.Failure(
                    HaspraErrorCodes.HunkTargetNotFound,
                    4,
                    $"Hunk #{hIdx + 1} target not found in '{relPath}'.");
            }

            if (matches.Count > 1 && !hunk.ReplaceAll)
            {
                return Result<PreparedEditFilePlan>.Failure(
                    HaspraErrorCodes.AmbiguousHunkTarget,
                    4,
                    $"Hunk #{hIdx + 1} target matched {matches.Count} times in '{relPath}'. Specify startLine/endLine or replaceAll=true.");
            }

            foreach (var matchStart in matches)
            {
                spans.Add(new ReplacementSpan(matchStart, matchStart + targetNorm.Length, replNorm));
            }
        }

        // Validate zero overlaps across all resolved spans against the original snapshot
        spans.Sort((a, b) =>
        {
            var cmp = a.Start.CompareTo(b.Start);
            return cmp != 0 ? cmp : a.End.CompareTo(b.End);
        });

        for (var i = 1; i < spans.Count; i++)
        {
            if (spans[i - 1].End > spans[i].Start)
            {
                return Result<PreparedEditFilePlan>.Failure(
                    HaspraErrorCodes.OverlappingHunks,
                    4,
                    $"Overlapping hunk target spans detected in '{relPath}'.");
            }
        }

        // Apply spans bottom-to-top (descending offset order)
        var builder = new StringBuilder(origNormalized);
        for (var i = spans.Count - 1; i >= 0; i--)
        {
            var span = spans[i];
            builder.Remove(span.Start, span.End - span.Start);
            builder.Insert(span.Start, span.Replacement);
        }

        var newNormalized = builder.ToString();
        var finalText = existing.LineEnding == "CRLF"
            ? newNormalized.Replace("\n", "\r\n")
            : newNormalized;
        var newBytes = EncodeUtf8Bytes(finalText, emitBom: existing.HadBom);

        if (newBytes.Length > MaxEditFileBytes)
        {
            return Result<PreparedEditFilePlan>.Failure(
                HaspraErrorCodes.PayloadTooLarge,
                5,
                $"Edited file '{relPath}' exceeds MaxEditFileBytes ({MaxEditFileBytes} bytes).");
        }

        var (diffLines, additions, deletions) = ComputeUnifiedDiff(origNormalized, newNormalized, isNewFile: false, isDelete: false);

        return Result<PreparedEditFilePlan>.Success(new PreparedEditFilePlan(
            RelativePath: relPath,
            ResolvedFullPath: fullPath,
            Op: "edit",
            BaseFileHash: existing.BaseHash,
            HadUtf8Bom: existing.HadBom,
            LineEnding: existing.LineEnding,
            NewContentBytes: newBytes,
            OriginalSizeBytes: existing.OriginalSizeBytes,
            HunkCount: edit.Hunks.Count,
            Additions: additions,
            Deletions: deletions,
            DiffLines: diffLines,
            DeletePreviewLines: null));
    }

    private static async Task<Result<ExistingUtf8File>> ReadUtf8FileForEditAsync(
        string relPath,
        string fullPath,
        CancellationToken ct)
    {
        var fi = new FileInfo(fullPath);
        if (fi.Length > MaxEditFileBytes)
        {
            return Result<ExistingUtf8File>.Failure(
                HaspraErrorCodes.PayloadTooLarge,
                5,
                $"File '{relPath}' ({fi.Length} bytes) exceeds MaxEditFileBytes ({MaxEditFileBytes} bytes).");
        }

        if (await BinaryFileDetector.IsBinaryOrInvalidUtf8Async(fullPath, ct).ConfigureAwait(false))
        {
            return Result<ExistingUtf8File>.Failure(
                HaspraErrorCodes.BinaryFileUnsupported,
                5,
                $"Binary or non-UTF-8 file is unsupported: '{relPath}'.");
        }

        var (exceededLimit, rawBytes) = await ReadBoundedFileBytesAsync(fullPath, MaxEditFileBytes, ct).ConfigureAwait(false);
        if (exceededLimit || rawBytes is null)
        {
            return Result<ExistingUtf8File>.Failure(
                HaspraErrorCodes.PayloadTooLarge,
                5,
                $"File '{relPath}' exceeds MaxEditFileBytes ({MaxEditFileBytes} bytes).");
        }

        var hadBom = rawBytes.Length >= 3 && rawBytes[0] == 0xEF && rawBytes[1] == 0xBB && rawBytes[2] == 0xBF;
        var offset = hadBom ? 3 : 0;

        string decoded;
        try
        {
            var strictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            decoded = strictUtf8.GetString(rawBytes, offset, rawBytes.Length - offset);
        }
        catch (DecoderFallbackException)
        {
            return Result<ExistingUtf8File>.Failure(
                HaspraErrorCodes.BinaryFileUnsupported,
                5,
                $"File '{relPath}' contains invalid UTF-8 byte sequences.");
        }

        if (decoded.Contains('\0'))
        {
            return Result<ExistingUtf8File>.Failure(
                HaspraErrorCodes.BinaryFileUnsupported,
                5,
                $"File '{relPath}' contains NUL bytes.");
        }

        var lineEnding = decoded.Contains("\r\n", StringComparison.Ordinal) ? "CRLF" : "LF";
        var normalized = decoded.Replace("\r\n", "\n");
        var baseHash = ComputeSha256Hash(rawBytes);

        return Result<ExistingUtf8File>.Success(new ExistingUtf8File(
            BaseHash: baseHash,
            HadBom: hadBom,
            LineEnding: lineEnding,
            NormalizedText: normalized,
            OriginalSizeBytes: rawBytes.LongLength));
    }

    private static List<int> FindMatchOffsets(string source, string target, int windowStart, int windowEnd, bool replaceAll)
    {
        var results = new List<int>();
        var pos = windowStart;
        var limit = windowEnd - target.Length;

        while (pos <= limit)
        {
            var idx = source.IndexOf(target, pos, windowEnd - pos, StringComparison.Ordinal);
            if (idx < 0) break;

            results.Add(idx);
            // For replaceAll use non-overlapping advances; for single-match ambiguity detection advance by 1
            pos = replaceAll ? idx + target.Length : idx + 1;
            if (!replaceAll && results.Count > 1)
            {
                // Still continue? Knowing >= 2 is enough to prove ambiguity, count exact up to a sensible cap
                if (results.Count >= 10) break;
            }
        }

        return results;
    }

    private static List<(int Start, int End)> ComputeLineOffsets(string normalizedText)
    {
        var offsets = new List<(int Start, int End)>();
        if (normalizedText.Length == 0)
        {
            offsets.Add((0, 0));
            return offsets;
        }

        var lineStart = 0;
        for (var i = 0; i < normalizedText.Length; i++)
        {
            if (normalizedText[i] == '\n')
            {
                offsets.Add((lineStart, i + 1));
                lineStart = i + 1;
            }
        }

        if (lineStart < normalizedText.Length)
        {
            offsets.Add((lineStart, normalizedText.Length));
        }

        return offsets;
    }

    private static string[] SplitLines(string normalizedText)
    {
        if (string.IsNullOrEmpty(normalizedText)) return [];
        var lines = normalizedText.Split('\n');
        // If text ends with trailing '\n', drop the empty synthetic element after the final newline
        if (lines.Length > 0 && lines[^1].Length == 0)
        {
            return lines[..^1];
        }
        return lines;
    }

    private static (List<EditDiffLineDto> DiffLines, int Additions, int Deletions) ComputeUnifiedDiff(
        string oldNormalized,
        string newNormalized,
        bool isNewFile,
        bool isDelete)
    {
        var oldLines = isNewFile ? [] : SplitLines(oldNormalized);
        var newLines = isDelete ? [] : SplitLines(newNormalized);

        var ops = ComputeLineDiffOps(oldLines, newLines);
        var additions = ops.Count(o => o.Kind == DiffOpKind.Add);
        var deletions = ops.Count(o => o.Kind == DiffOpKind.Delete);

        var result = new List<EditDiffLineDto>();
        if (ops.Count == 0 || (additions == 0 && deletions == 0))
        {
            return (result, 0, 0);
        }

        const int contextRadius = 3;
        var changeIndices = new List<int>();
        for (var i = 0; i < ops.Count; i++)
        {
            if (ops[i].Kind != DiffOpKind.Equal) changeIndices.Add(i);
        }

        var ranges = new List<(int Start, int End)>();
        foreach (var idx in changeIndices)
        {
            var start = Math.Max(0, idx - contextRadius);
            var end = Math.Min(ops.Count - 1, idx + contextRadius);
            if (ranges.Count > 0 && start <= ranges[^1].End + 1)
            {
                ranges[^1] = (ranges[^1].Start, Math.Max(ranges[^1].End, end));
            }
            else
            {
                ranges.Add((start, end));
            }
        }

        foreach (var (start, end) in ranges)
        {
            var slice = ops.GetRange(start, end - start + 1);
            var oldCount = slice.Count(o => o.Kind != DiffOpKind.Add);
            var newCount = slice.Count(o => o.Kind != DiffOpKind.Delete);
            var oldStart = oldCount == 0 ? 0 : slice.First(o => o.OldLine.HasValue).OldLine!.Value;
            var newStart = newCount == 0 ? 0 : slice.First(o => o.NewLine.HasValue).NewLine!.Value;

            result.Add(new EditDiffLineDto("hunk", null, null, $"@@ -{oldStart},{oldCount} +{newStart},{newCount} @@"));
            foreach (var op in slice)
            {
                var type = op.Kind switch
                {
                    DiffOpKind.Add => "add",
                    DiffOpKind.Delete => "del",
                    _ => "ctx"
                };
                result.Add(new EditDiffLineDto(type, op.OldLine, op.NewLine, op.Text));
            }
        }

        return (result, additions, deletions);
    }

    private static List<DiffLineOp> ComputeLineDiffOps(string[] oldLines, string[] newLines)
    {
        // Trim common prefix and suffix to keep DP matrix tiny even on large files
        var prefix = 0;
        var minLen = Math.Min(oldLines.Length, newLines.Length);
        while (prefix < minLen && string.Equals(oldLines[prefix], newLines[prefix], StringComparison.Ordinal))
        {
            prefix++;
        }

        var suffix = 0;
        while (suffix < (minLen - prefix) &&
               string.Equals(oldLines[oldLines.Length - 1 - suffix], newLines[newLines.Length - 1 - suffix], StringComparison.Ordinal))
        {
            suffix++;
        }

        var ops = new List<DiffLineOp>(oldLines.Length + newLines.Length);
        for (var i = 0; i < prefix; i++)
        {
            ops.Add(new DiffLineOp(DiffOpKind.Equal, i + 1, i + 1, oldLines[i]));
        }

        var midOldLen = oldLines.Length - prefix - suffix;
        var midNewLen = newLines.Length - prefix - suffix;

        if (midOldLen > 0 && midNewLen > 0 && (long)midOldLen * midNewLen <= 250_000)
        {
            var dp = new int[midOldLen + 1, midNewLen + 1];
            for (var i = midOldLen - 1; i >= 0; i--)
            {
                for (var j = midNewLen - 1; j >= 0; j--)
                {
                    dp[i, j] = string.Equals(oldLines[prefix + i], newLines[prefix + j], StringComparison.Ordinal)
                        ? dp[i + 1, j + 1] + 1
                        : Math.Max(dp[i + 1, j], dp[i, j + 1]);
                }
            }

            int a = 0, b = 0;
            while (a < midOldLen && b < midNewLen)
            {
                if (string.Equals(oldLines[prefix + a], newLines[prefix + b], StringComparison.Ordinal))
                {
                    ops.Add(new DiffLineOp(DiffOpKind.Equal, prefix + a + 1, prefix + b + 1, oldLines[prefix + a]));
                    a++;
                    b++;
                }
                else if (dp[a + 1, b] >= dp[a, b + 1])
                {
                    ops.Add(new DiffLineOp(DiffOpKind.Delete, prefix + a + 1, null, oldLines[prefix + a]));
                    a++;
                }
                else
                {
                    ops.Add(new DiffLineOp(DiffOpKind.Add, null, prefix + b + 1, newLines[prefix + b]));
                    b++;
                }
            }

            while (a < midOldLen)
            {
                ops.Add(new DiffLineOp(DiffOpKind.Delete, prefix + a + 1, null, oldLines[prefix + a]));
                a++;
            }

            while (b < midNewLen)
            {
                ops.Add(new DiffLineOp(DiffOpKind.Add, null, prefix + b + 1, newLines[prefix + b]));
                b++;
            }
        }
        else
        {
            // Fallback for massive divergent regions without blowing memory
            for (var a = 0; a < midOldLen; a++)
            {
                ops.Add(new DiffLineOp(DiffOpKind.Delete, prefix + a + 1, null, oldLines[prefix + a]));
            }
            for (var b = 0; b < midNewLen; b++)
            {
                ops.Add(new DiffLineOp(DiffOpKind.Add, null, prefix + b + 1, newLines[prefix + b]));
            }
        }

        for (var s = 0; s < suffix; s++)
        {
            var oldIdx = oldLines.Length - suffix + s;
            var newIdx = newLines.Length - suffix + s;
            ops.Add(new DiffLineOp(DiffOpKind.Equal, oldIdx + 1, newIdx + 1, oldLines[oldIdx]));
        }

        return ops;
    }

    private static void AppendUnifiedDiffText(StringBuilder sb, PreparedEditFilePlan plan)
    {
        var fromHeader = plan.Op == "create" ? "/dev/null" : $"a/{plan.RelativePath}";
        var toHeader = plan.Op == "delete" ? "/dev/null" : $"b/{plan.RelativePath}";
        sb.Append("--- ").AppendLine(fromHeader);
        sb.Append("+++ ").AppendLine(toHeader);

        if (plan.DiffLines is not null)
        {
            foreach (var line in plan.DiffLines)
            {
                switch (line.Type)
                {
                    case "hunk":
                        sb.AppendLine(line.Text);
                        break;
                    case "add":
                        sb.Append('+').AppendLine(line.Text);
                        break;
                    case "del":
                        sb.Append('-').AppendLine(line.Text);
                        break;
                    default:
                        sb.Append(' ').AppendLine(line.Text);
                        break;
                }
            }
        }
    }

    private static string ComputeDominantOp(IReadOnlyList<PreparedEditFilePlan> files)
    {
        if (files.Any(f => f.Op == "delete")) return "DELETE";
        if (files.Any(f => f.Op == "overwrite")) return "OVERWRITE";
        if (files.Any(f => f.Op == "create")) return "CREATE";
        return "EDIT";
    }

    private static byte[] EncodeUtf8Bytes(string text, bool emitBom)
    {
        var strictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
        var payloadBytes = strictUtf8.GetBytes(text);
        if (!emitBom)
        {
            return payloadBytes;
        }

        var withBom = new byte[payloadBytes.Length + 3];
        withBom[0] = 0xEF;
        withBom[1] = 0xBB;
        withBom[2] = 0xBF;
        Buffer.BlockCopy(payloadBytes, 0, withBom, 3, payloadBytes.Length);
        return withBom;
    }

    private static string ComputeSha256Hash(byte[] bytes) =>
        $"sha256:{Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()}";

    private static async Task<(bool ExceededLimit, string? Hash)> ComputeBoundedFileSha256Async(
        string fullPath,
        long maxBytes,
        CancellationToken ct)
    {
        await using var fs = new FileStream(
            fullPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite,
            bufferSize: 8192,
            useAsync: true);

        if (fs.CanSeek && fs.Length > maxBytes)
        {
            return (true, null);
        }

        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[8192];
        long totalRead = 0;

        while (true)
        {
            var read = await fs.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            totalRead += read;
            if (totalRead > maxBytes)
            {
                return (true, null);
            }

            hasher.AppendData(buffer, 0, read);
        }

        var hashHex = Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
        return (false, $"sha256:{hashHex}");
    }

    private static async Task<(bool ExceededLimit, byte[]? Bytes)> ReadBoundedFileBytesAsync(
        string fullPath,
        int maxBytes,
        CancellationToken ct)
    {
        await using var fs = new FileStream(
            fullPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite,
            bufferSize: 8192,
            useAsync: true);

        if (fs.CanSeek && fs.Length > maxBytes)
        {
            return (true, null);
        }

        var initialCapacity = fs.CanSeek ? (int)Math.Min(fs.Length, maxBytes) : 8192;
        using var ms = new MemoryStream(initialCapacity);
        var buffer = new byte[8192];
        long totalRead = 0;

        while (true)
        {
            var read = await fs.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            totalRead += read;
            if (totalRead > maxBytes)
            {
                return (true, null);
            }

            ms.Write(buffer, 0, read);
        }

        return (false, ms.ToArray());
    }

    private static async Task MoveOverwriteWithRetryAsync(string tempPath, string destPath, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(tempPath, destPath, overwrite: true);
                return;
            }
            catch (Exception ex) when ((ex is UnauthorizedAccessException or IOException) &&
                                       attempt < MoveMaxAttempts &&
                                       File.Exists(tempPath))
            {
                await Task.Delay(attempt * 15, ct).ConfigureAwait(false);
            }
        }
    }

    private async Task RollbackCommittedAsync(List<StagedCommitEntry> committed)
    {
        for (var i = committed.Count - 1; i >= 0; i--)
        {
            var entry = committed[i];
            try
            {
                if (entry.BackupPath is not null && File.Exists(entry.BackupPath))
                {
                    await MoveOverwriteWithRetryAsync(entry.BackupPath, entry.FullPath, CancellationToken.None)
                        .ConfigureAwait(false);
                }
                else if (string.Equals(entry.Plan.BaseFileHash, AbsentBaseHash, StringComparison.Ordinal) &&
                         File.Exists(entry.FullPath))
                {
                    File.Delete(entry.FullPath);
                }
            }
            catch (Exception rbEx)
            {
                var baseRbEx = rbEx.GetBaseException();
                logger.LogWarning(
                    "Best-effort rollback failed for '{FilePath}' ({ExceptionType}): {SafeMessage}",
                    entry.Plan.RelativePath,
                    baseRbEx.GetType().Name,
                    outputRedactor.Redact(baseRbEx.Message));
            }
        }
    }

    private static void CleanupTempFiles(List<StagedCommitEntry> staged)
    {
        foreach (var entry in staged)
        {
            try { if (entry.TempPath is not null && File.Exists(entry.TempPath)) File.Delete(entry.TempPath); } catch { }
            try { if (entry.BackupPath is not null && File.Exists(entry.BackupPath)) File.Delete(entry.BackupPath); } catch { }
        }
    }

    private sealed record ExistingUtf8File(
        string BaseHash,
        bool HadBom,
        string LineEnding,
        string NormalizedText,
        long OriginalSizeBytes);

    private sealed record ReplacementSpan(int Start, int End, string Replacement);

    private sealed record StagedCommitEntry(
        PreparedEditFilePlan Plan,
        string FullPath,
        string? TempPath,
        string? BackupPath);

    private enum DiffOpKind { Equal, Add, Delete }

    private sealed record DiffLineOp(DiffOpKind Kind, int? OldLine, int? NewLine, string Text);
}
