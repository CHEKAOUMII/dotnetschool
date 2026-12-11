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
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(clock);

        List<EntityEntry<RuleCyclePolicy>> entries = CollectPendingPolicies(db);
        if (entries.Count == 0)
        {
            return;
        }

        ValidateEntries(
            db,
            entries,
            snapshotAccessor,
            clock,
            ruleSetId => db.RuleSets.IgnoreQueryFilters().AsNoTracking()
                .Where(set => set.Id == ruleSetId).Select(set => set.SchoolYear).SingleOrDefault());
    }

    internal static async Task ThrowIfBlockedAsync(Pencil2DbContext db,
        Func<ISchoolYearCalendarSnapshot?>? snapshotAccessor, TimeProvider clock, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(clock);

        List<EntityEntry<RuleCyclePolicy>> entries = CollectPendingPolicies(db);
        if (entries.Count == 0)
        {
            return;
        }

        Dictionary<int, string> dbRuleSetYears = await LoadUntrackedRuleYearsAsync(db, entries, ct).ConfigureAwait(false);
        ValidateEntries(
            db,
            entries,
            snapshotAccessor,
            clock,
            ruleSetId => dbRuleSetYears.GetValueOrDefault(ruleSetId));
    }

    private static List<EntityEntry<RuleCyclePolicy>> CollectPendingPolicies(Pencil2DbContext db) =>
        db.ChangeTracker.Entries<RuleCyclePolicy>()
            .Where(entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .ToList();

    private static async Task<Dictionary<int, string>> LoadUntrackedRuleYearsAsync(
        Pencil2DbContext db, List<EntityEntry<RuleCyclePolicy>> entries, CancellationToken ct)
    {
        HashSet<int> missingIds = new();
        foreach (EntityEntry<RuleCyclePolicy> entry in entries)
        {
            CollectIfUntracked(db, entry.Property(row => row.RuleSetId).CurrentValue, missingIds);
            if (entry.State == EntityState.Modified)
            {
                CollectIfUntracked(db, entry.Property(row => row.RuleSetId).OriginalValue, missingIds);
            }
        }

        if (missingIds.Count == 0)
        {
            return new Dictionary<int, string>();
        }

        int[] ids = [.. missingIds];
        return await db.RuleSets.IgnoreQueryFilters().AsNoTracking()
            .Where(set => ids.Contains(set.Id))
            .ToDictionaryAsync(set => set.Id, set => set.SchoolYear, ct)
            .ConfigureAwait(false);
    }

    private static void CollectIfUntracked(Pencil2DbContext db, int ruleSetId, HashSet<int> missingIds)
    {
        bool tracked = db.ChangeTracker.Entries<RuleSet>()
            .Any(candidate => candidate.Entity.Id == ruleSetId);
        if (!tracked)
        {
            missingIds.Add(ruleSetId);
        }
    }

    private static void ValidateEntries(
        Pencil2DbContext db,
        List<EntityEntry<RuleCyclePolicy>> entries,
        Func<ISchoolYearCalendarSnapshot?>? snapshotAccessor,
        TimeProvider clock,
        Func<int, string?> resolveDbRuleYear)
    {
        foreach (EntityEntry<RuleCyclePolicy> entry in entries)
        {
            CheckYear(db, entry, entry.Property(row => row.RuleSetId).CurrentValue, snapshotAccessor, clock, resolveDbRuleYear);
            if (entry.State == EntityState.Modified)
            {
                CheckYear(db, entry, entry.Property(row => row.RuleSetId).OriginalValue, snapshotAccessor, clock, resolveDbRuleYear);
            }
        }
    }

    private static void CheckYear(Pencil2DbContext db, EntityEntry entry, int ruleSetId,
        Func<ISchoolYearCalendarSnapshot?>? snapshotAccessor, TimeProvider clock, Func<int, string?> resolveDbRuleYear)
    {
        EntityEntry<RuleSet>? tracked = db.ChangeTracker.Entries<RuleSet>()
            .FirstOrDefault(candidate => candidate.Entity.Id == ruleSetId);
        string? year = tracked?.Entity.SchoolYear ?? resolveDbRuleYear(ruleSetId);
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
