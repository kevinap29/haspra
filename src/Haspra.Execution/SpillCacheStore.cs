using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Haspra.Core.Common;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Haspra.Execution;

public sealed partial class SpillCacheStore(
    IHaspraPathProvider pathProvider,
    IOutputRedactor outputRedactor,
    IOptions<HaspraOptions> options,
    ILogger<SpillCacheStore> logger) : ISpillCacheStore
{
    private readonly SemaphoreSlim _fifoLock = new(1, 1);

    [GeneratedRegex("^sp_[0-9]{8}_[a-z0-9]{6,16}$", RegexOptions.Compiled)]
    private static partial Regex SpillIdRegex();

    public async Task<SpillBudgetResult> ApplyBudgetAsync(string fullText, CancellationToken ct = default)
    {
        var redacted = outputRedactor.Redact(fullText ?? string.Empty);
        var maxInlineBytes = options.Value.SpillCache.MaxInlineBytes;
        var totalBytes = Encoding.UTF8.GetByteCount(redacted);
        var totalLines = CountLines(redacted);

        if (totalBytes <= maxInlineBytes)
            return new SpillBudgetResult(redacted, false, null, totalLines, totalBytes);

        var truncatedInline = TruncateUtf8Safe(redacted, maxInlineBytes);
        var spillId = await WriteSpillFileAsync(redacted, ct).ConfigureAwait(false);
        return new SpillBudgetResult(truncatedInline, true, spillId, totalLines, totalBytes);
    }

    public string TruncateInline(string text)
    {
        var redacted = outputRedactor.Redact(text ?? string.Empty);
        return TruncateUtf8Safe(redacted, options.Value.SpillCache.MaxInlineBytes);
    }

    public async Task<Result<SpillSliceResult>> ReadSpillSliceAsync(string spillId, int startLine, int endLine, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(spillId) || !SpillIdRegex().IsMatch(spillId))
            return Result<SpillSliceResult>.Failure(HaspraErrorCodes.ValidationFailed, 1, "Invalid spillId format.");

        var path = Path.Combine(pathProvider.SpillsDirectory, $"{spillId}.txt");
        if (!File.Exists(path))
            return Result<SpillSliceResult>.Failure(HaspraErrorCodes.SpillNotFound, 5, $"Spill file '{spillId}' not found or expired.");

        var lines = await File.ReadAllLinesAsync(path, Encoding.UTF8, ct).ConfigureAwait(false);
        var totalLines = lines.Length;
        var clampedStart = Math.Clamp(startLine, 1, Math.Max(1, totalLines));
        var clampedEnd = Math.Clamp(endLine, clampedStart, Math.Max(1, totalLines));
        var slice = totalLines == 0 ? string.Empty : string.Join("\n", lines.Skip(clampedStart - 1).Take(clampedEnd - clampedStart + 1));

        return Result<SpillSliceResult>.Success(new SpillSliceResult(spillId, clampedStart, clampedEnd, totalLines, slice));
    }

    public void PurgeAll()
    {
        try
        {
            if (!Directory.Exists(pathProvider.SpillsDirectory)) return;
            foreach (var file in Directory.EnumerateFiles(pathProvider.SpillsDirectory, "sp_*.txt"))
            {
                try { File.Delete(file); } catch { }
            }
        }
        catch (Exception ex) { logger.LogWarning(ex, "Error while purging spill cache directory."); }
    }

    public static string TruncateUtf8Safe(string text, int maxBytes)
    {
        if (maxBytes <= 0 || string.IsNullOrEmpty(text)) return string.Empty;
        if (Encoding.UTF8.GetByteCount(text) <= maxBytes) return text;

        var sb = new StringBuilder();
        var usedBytes = 0;
        var lastNewlineLen = -1;

        foreach (var rune in text.EnumerateRunes())
        {
            var runeBytes = rune.Utf8SequenceLength;
            if (usedBytes + runeBytes > maxBytes) break;
            sb.Append(rune);
            usedBytes += runeBytes;
            if (rune.Value == '\n') lastNewlineLen = sb.Length;
        }

        if (lastNewlineLen > 0 && lastNewlineLen >= sb.Length / 2)
            return sb.ToString(0, lastNewlineLen).TrimEnd('\r', '\n');

        return sb.ToString();
    }

    private async Task<string> WriteSpillFileAsync(string content, CancellationToken ct)
    {
        await _fifoLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            pathProvider.EnsureDirectoriesExist();
            var maxFileBytes = (int)Math.Min(int.MaxValue, options.Value.SpillCache.MaxFileBytes);
            var boundedContent = Encoding.UTF8.GetByteCount(content) > maxFileBytes
                ? TruncateUtf8Safe(content, maxFileBytes) : content;

            var randHex = Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant();
            var spillId = $"sp_{DateTime.UtcNow:yyyyMMdd}_{randHex}";
            var targetPath = Path.Combine(pathProvider.SpillsDirectory, $"{spillId}.txt");

            await File.WriteAllTextAsync(targetPath, boundedContent, new UTF8Encoding(false), ct).ConfigureAwait(false);
            if (!OperatingSystem.IsWindows())
            {
                try { File.SetUnixFileMode(targetPath, UnixFileMode.UserRead | UnixFileMode.UserWrite); } catch { }
            }

            EnforceFifoLimit(options.Value.SpillCache.MaxFiles, targetPath);
            return spillId;
        }
        finally { _fifoLock.Release(); }
    }

    private void EnforceFifoLimit(int maxFiles, string? protectedFilePath = null)
    {
        try
        {
            var files = new DirectoryInfo(pathProvider.SpillsDirectory)
                .EnumerateFiles("sp_*.txt")
                .OrderBy(f => string.Equals(f.FullName, protectedFilePath, StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                .ThenBy(f => f.LastWriteTimeUtc)
                .ThenBy(f => f.Name, StringComparer.Ordinal)
                .ToList();

            var excess = files.Count - maxFiles;
            for (var i = 0; i < excess; i++) { try { files[i].Delete(); } catch { } }
        }
        catch { }
    }

    private static int CountLines(string text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        var count = 1;
        foreach (var ch in text) { if (ch == '\n') count++; }
        return count;
    }
}
