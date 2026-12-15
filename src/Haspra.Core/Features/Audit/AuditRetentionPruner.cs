using Haspra.Core.Common;
using Haspra.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Haspra.Core.Features.Audit;

public sealed class AuditRetentionPruner(
    IDbContextFactory<HaspraDbContext> dbContextFactory,
    ILogger<AuditRetentionPruner> logger) : IAuditRetentionPruner
{
    public async Task<AuditPruneResult> PruneAsync(
        int maxAgeDays = 30,
        int maxRows = 50_000,
        CancellationToken ct = default)
    {
        var safeDays = Math.Max(1, maxAgeDays);
        var safeMaxRows = Math.Max(1, maxRows);
        var cutoffIso = DateTime.UtcNow.AddDays(-safeDays).ToString("O");

        await using var db = await dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        // 1. Delete entries older than maxAgeDays (ISO-8601 UTC strings sort lexicographically)
        var deletedByAge = await db.AuditEntries
            .Where(a => string.Compare(a.TimestampUtc, cutoffIso) < 0)
            .ExecuteDeleteAsync(ct)
            .ConfigureAwait(false);

        // 2. Enforce maxRows cap by deleting oldest entries beyond the newest safeMaxRows
        var totalRemaining = await db.AuditEntries.CountAsync(ct).ConfigureAwait(false);
        var deletedByCap = 0;

        if (totalRemaining > safeMaxRows)
        {
            var excess = totalRemaining - safeMaxRows;
            var idsToDelete = await db.AuditEntries
                .AsNoTracking()
                .OrderBy(a => a.TimestampUtc)
                .ThenBy(a => a.Id)
                .Take(excess)
                .Select(a => a.Id)
                .ToListAsync(ct)
                .ConfigureAwait(false);

            // Batch deletes in chunks of 500 to stay well below SQLite's parameter limit
            const int chunkSize = 500;
            for (var offset = 0; offset < idsToDelete.Count; offset += chunkSize)
            {
                var chunk = idsToDelete.Skip(offset).Take(chunkSize).ToList();
                deletedByCap += await db.AuditEntries
                    .Where(a => chunk.Contains(a.Id))
                    .ExecuteDeleteAsync(ct)
                    .ConfigureAwait(false);
            }
        }

        var totalDeleted = deletedByAge + deletedByCap;
        if (totalDeleted > 0)
        {
            logger.LogInformation(
                "Audit retention pruner removed {TotalDeleted} row(s) ({ByAge} older than {Days}d, {ByCap} over cap {MaxRows}).",
                totalDeleted, deletedByAge, safeDays, deletedByCap, safeMaxRows);
        }

        return new AuditPruneResult(deletedByAge, deletedByCap, totalDeleted);
    }
}
