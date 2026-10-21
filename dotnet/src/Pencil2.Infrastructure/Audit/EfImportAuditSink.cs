// Task 7: persists the single Imported audit row for a committed import run.
// Counts (not row payloads) go into AfterJson so the audit log never becomes a
// second copy of imported data.

using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.ImportCenter;
using Pencil2.Domain.Common;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Audit;

public sealed class EfImportAuditSink : IImportAuditSink
{
    /// <summary>audit_log.reason is capped at 512 characters.</summary>
    private const int ReasonMaxLength = 512;

    private readonly IDbContextFactory<Pencil2DbContext> _factory;
    private readonly TimeProvider _clock;

    public EfImportAuditSink(IDbContextFactory<Pencil2DbContext> factory, TimeProvider clock)
    {
        _factory = factory;
        _clock = clock;
    }

    public async Task RecordCommittedAsync(
        ImportCommitResult result,
        ImportContext context,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(context);

        var summary = new SortedDictionary<string, object?>(StringComparer.Ordinal)
        {
            ["kind"] = result.Kind.ToString(),
            ["fileName"] = result.FileName,
            ["committedRows"] = result.CommittedRows,
            ["skippedRows"] = result.SkippedRows,
            ["rejectCount"] = result.Rejects.Count,
            ["saveState"] = result.SaveState.ToString(),
        };

        var entry = new AuditLogEntry
        {
            UtcAt = _clock.GetUtcNow().UtcDateTime,
            ActorUserId = context.ActorUserId,
            Action = AuditAction.Imported,
            EntityType = "ImportRun",
            EntityId = result.Kind.ToString(),
            CycleCode = context.CycleCode,
            BeforeJson = null,
            AfterJson = JsonSerializer.Serialize(summary),
            Reason = result.FileName.Length <= ReasonMaxLength
                ? result.FileName
                : result.FileName[..ReasonMaxLength],
        };

        await using Pencil2DbContext db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        db.AuditLog.Add(entry);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }
}
