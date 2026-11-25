using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Lookups;

namespace Pencil2.Infrastructure.Data.StageRules;

internal static class RulePolicyWriteGuard
{
    internal static void ThrowIfBlocked(Pencil2DbContext db,
        Func<ISchoolYearCalendarSnapshot?>? snapshotAccessor, TimeProvider clock)
    {
        foreach (EntityEntry<RuleCyclePolicy> entry in db.ChangeTracker.Entries<RuleCyclePolicy>()
            .Where(entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            CheckYear(db, entry, entry.Property(row => row.RuleSetId).CurrentValue, snapshotAccessor, clock);
            if (entry.State == EntityState.Modified)
            {
                CheckYear(db, entry, entry.Property(row => row.RuleSetId).OriginalValue, snapshotAccessor, clock);
            }
        }
    }

    private static void CheckYear(Pencil2DbContext db, EntityEntry entry, int ruleSetId,
        Func<ISchoolYearCalendarSnapshot?>? snapshotAccessor, TimeProvider clock)
    {
        EntityEntry<RuleSet>? tracked = db.ChangeTracker.Entries<RuleSet>()
            .FirstOrDefault(candidate => candidate.Entity.Id == ruleSetId);
        string? year = tracked?.Entity.SchoolYear ?? db.RuleSets.IgnoreQueryFilters().AsNoTracking()
            .Where(set => set.Id == ruleSetId).Select(set => set.SchoolYear).SingleOrDefault();
        RequireYear(db, entry, year, snapshotAccessor, clock);
        if (tracked?.State == EntityState.Modified)
        {
            RequireYear(db, entry, tracked.Property(set => set.SchoolYear).OriginalValue, snapshotAccessor, clock);
        }
    }

    private static void RequireYear(Pencil2DbContext db, EntityEntry entry, string? year,
        Func<ISchoolYearCalendarSnapshot?>? snapshotAccessor, TimeProvider clock)
    {
        if (year == SchoolYearCalendar.FromTimeProvider(clock))
        {
            if (snapshotAccessor is null || snapshotAccessor() is { } snapshot && !snapshot.IsClosed(year))
            {
                return;
            }
        }
        else if (ConfirmedCorrection.Current is { } correction
            && (RuleCorrectionPlan.IsConfirmed(db, entry, correction)
                || RulePackageCorrectionPlan.IsConfirmed(db, entry, correction)))
        {
            return;
        }

        throw new BusinessRuleException(AcademicWriteGuard.DefaultYearClosedReason,
            AcademicWriteGuardErrorCodes.NonCurrentYear);
    }
}
