using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Importing;

namespace Pencil2.Infrastructure.Data;

/// <summary>
/// SaveChanges backstop refusing writes to closed school years (D-SA2, Task 9).
/// Runs inside the <see cref="Pencil2DbContext"/> save overrides, before timestamps are
/// stamped, so service-guard bypasses (direct repository writes, Visual Studio refactors
/// that drop a guard call) still fail closed with <c>YEAR_CLOSED</c>. This is a
/// defense-in-depth backstop, not a security boundary: in-process callers can construct
/// a context without a snapshot accessor and skip the check.
/// </summary>
/// <remarks>
/// Explicit allowlist, each entry with its reason:
/// <list type="bullet">
/// <item><c>SchoolYearRow</c> (the <c>school_years</c> table itself): close, reopen,
/// date, and expiry writes must land even when the year they describe is closed.</item>
/// <item><c>AuditLogEntry</c> (the <c>audit_log</c> table and the retention purge): audit
/// rows carry no <c>SchoolYear</c> property, so the backstop never inspects them; the
/// retention purge only deletes those rows.</item>
/// <item>First-run setup: creates users, identity, and settings rows, none of which
/// carries a <c>SchoolYear</c> property.</item>
/// <item>Restore: swaps the database file on disk (<c>EncryptedBackupService</c>) and
/// never goes through <c>SaveChanges</c>.</item>
/// <item>The Electron database importer: stages rows with direct ADO.NET
/// (<c>SqliteImportTarget</c>), never through <c>SaveChanges</c>; its writes are
/// covered by <c>BulkWriteAllowlistTests</c> instead.</item>
/// <item>Import-attempt metadata (<c>import_batches</c>): a batch records which
/// school year a request touched, including an attempt that the academic guard
/// refused. It carries no academic data, and the corresponding data writes are
/// still checked against the closed year in the same save.</item>
/// </list>
/// </remarks>
public static class ClosedYearBackstop
{
    /// <summary>
    /// Year-scoped entity types the backstop never inspects. Every other entity with a
    /// <c>SchoolYear</c> property is refused when that year is closed.
    /// </summary>
    public static IReadOnlySet<Type> AllowlistedEntityTypes { get; } = new HashSet<Type>
    {
        typeof(SchoolYearRow),
        typeof(ImportBatch),
    };

    /// <summary>
    /// Throws <c>YEAR_CLOSED</c> when the pending save writes a closed school year.
    /// A missing accessor means the backstop is not installed (tests, design-time) and
    /// skips the check; an installed accessor returning no snapshot fails closed.
    /// </summary>
    public static void ThrowIfBlocked(DbContext context, Func<ISchoolYearCalendarSnapshot?>? snapshotAccessor)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (snapshotAccessor is null)
        {
            return;
        }

        List<EntityEntry> scoped = new();
        foreach (EntityEntry entry in context.ChangeTracker.Entries())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted))
            {
                continue;
            }

            if (AllowlistedEntityTypes.Contains(entry.Entity.GetType()))
            {
                continue;
            }

            if (entry.Metadata.FindProperty("SchoolYear") is null)
            {
                continue;
            }

            scoped.Add(entry);
        }

        if (scoped.Count == 0)
        {
            return;
        }

        ISchoolYearCalendarSnapshot? snapshot = snapshotAccessor();
        if (snapshot is null)
        {
            throw new BusinessRuleException(
                AcademicWriteGuard.DefaultYearClosedReason,
                AcademicWriteGuardErrorCodes.YearClosed);
        }

        foreach (EntityEntry entry in scoped)
        {
            if (snapshot.IsClosed(ReadYear(entry, current: true)))
            {
                throw new BusinessRuleException(
                    AcademicWriteGuard.DefaultYearClosedReason,
                    AcademicWriteGuardErrorCodes.YearClosed);
            }

            if (entry.State == EntityState.Modified && snapshot.IsClosed(ReadYear(entry, current: false)))
            {
                throw new BusinessRuleException(
                    AcademicWriteGuard.DefaultYearClosedReason,
                    AcademicWriteGuardErrorCodes.YearClosed);
            }
        }
    }

    private static string ReadYear(EntityEntry entry, bool current)
    {
        PropertyEntry property = entry.Property("SchoolYear");
        object? value = current ? property.CurrentValue : property.OriginalValue;
        return value as string ?? string.Empty;
    }
}
