// Task 21 / D-RF9: audit_log retention. Rows older than the retention window
// (the systemLogsRetentionDays setting, default 730 days = two school years)
// are deleted in chunks once after startup, and one 'Purged' audit row records
// the deleted count. This is the one allowlisted bulk delete
// (BulkWriteAllowlistTests); App starts it under the database lifecycle gate.
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Pencil2.Application.SettingsMin;
using Pencil2.Domain.Common;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Audit;

public sealed class AuditRetentionService(
    AmbientDbScope db,
    ISettingsStore settings,
    TimeProvider? clock = null)
{
    public const int DefaultRetentionDays = 730;
    internal const int MinRetentionDays = 365;

    private readonly AmbientDbScope _db = db ?? throw new ArgumentNullException(nameof(db));
    private readonly ISettingsStore _settings = settings ?? throw new ArgumentNullException(nameof(settings));
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>
    /// Deletes audit rows older than the retention cutoff and writes one
    /// <see cref="AuditAction.Purged"/> row with the deleted count. The Purged
    /// row itself is only written when something was deleted. Returns the count.
    /// </summary>
    public async Task<int> PurgeAsync(CancellationToken ct = default)
    {
        int retentionDays = ResolveRetentionDays(
            await _settings.GetAsync(AllowedSettingsKeys.SystemLogsRetentionDays, ct).ConfigureAwait(false));
        DateTime cutoff = _clock.GetUtcNow().UtcDateTime.AddDays(-retentionDays);
        string cutoffText = UtcTextValueConverter.ToText(cutoff);
        DateTime now = _clock.GetUtcNow().UtcDateTime;

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        // One transaction: the deletes and the Purged row land together or not
        // at all. Inside a unit the purge joins the unit's transaction.
        await using IDbContextTransaction? transaction = _db.HasActiveUnit
            ? null
            : await context.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
        int deleted = 0;
        while (true)
        {
            int chunk = await context.Database.ExecuteSqlRawAsync(
                """
                DELETE FROM audit_log WHERE id IN (
                  SELECT id FROM audit_log WHERE utc_at < {0} LIMIT 500
                )
                """,
                [P(cutoffText, SqliteType.Text)], ct).ConfigureAwait(false);
            if (chunk == 0)
            {
                break;
            }

            deleted += chunk;
        }

        if (deleted > 0)
        {
            // AuditLogEntry is deliberately not self-audited, so this save does
            // not recurse through the interceptor.
            context.Add(new AuditLogEntry
            {
                UtcAt = now,
                Action = AuditAction.Purged,
                EntityType = nameof(AuditLogEntry),
                EntityId = cutoffText,
                AfterJson = JsonSerializer.Serialize(new { purgedRows = deleted, retentionDays }),
            });
            await context.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        if (transaction is not null)
        {
            await transaction.CommitAsync(ct).ConfigureAwait(false);
        }

        return deleted;
    }

    /// <summary>
    /// An unset or invalid setting falls back to the 730-day default (D-RF9).
    /// Values between 1 and 364 are clamped to the 365-day floor (D-SF3).
    /// </summary>
    internal static int ResolveRetentionDays(string? configured)
    {
        if (string.IsNullOrWhiteSpace(configured)
            || !int.TryParse(configured, System.Globalization.CultureInfo.InvariantCulture, out int days)
            || days < 1)
        {
            return DefaultRetentionDays;
        }

        if (days < MinRetentionDays)
        {
            return MinRetentionDays;
        }

        return days;
    }

    private static SqliteParameter P(object? value, SqliteType type) =>
        new() { Value = value ?? DBNull.Value, SqliteType = type };
}
