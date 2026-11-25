using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;

namespace Pencil2.Infrastructure.Data.StageRules;

internal static class PublishedRuleRowGuard
{
    internal static void ThrowIfBlocked(Pencil2DbContext db)
    {
        List<EntityEntry<RuleSet>> changedHeaders = db.ChangeTracker.Entries<RuleSet>()
            .Where(entry => entry.State == EntityState.Modified
                && entry.Property(set => set.Status).IsModified)
            .ToList();
        if (changedHeaders.Count > 0)
        {
            int[] headerIds = changedHeaders.Select(entry => entry.Entity.Id).ToArray();
            Dictionary<int, string> persisted = db.RuleSets.IgnoreQueryFilters().AsNoTracking()
                .Where(set => headerIds.Contains(set.Id))
                .ToDictionary(set => set.Id, set => set.Status);
            foreach (EntityEntry<RuleSet> entry in changedHeaders)
            {
                if (persisted.TryGetValue(entry.Entity.Id, out string? status)
                    && ((status == RuleSetStatuses.Active
                            && entry.Entity.Status is not (RuleSetStatuses.Active or RuleSetStatuses.Closed))
                        || (status == RuleSetStatuses.Closed && entry.Entity.Status != RuleSetStatuses.Closed)))
                {
                    throw new InvalidOperationException("Published rule revisions cannot be returned to draft.");
                }
            }
        }

        List<EntityEntry> rows = db.ChangeTracker.Entries()
            .Where(entry => entry.Entity is CoefficientRule or ExamCountRule or SubjectWeightRule or RuleCyclePolicy)
            .Where(entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .ToList();
        if (rows.Count == 0)
        {
            return;
        }

        HashSet<int> newHeaders = db.ChangeTracker.Entries<RuleSet>()
            .Where(entry => entry.State == EntityState.Added)
            .Select(entry => entry.Property(set => set.Id).CurrentValue)
            .ToHashSet();
        HashSet<int> ids = rows.SelectMany(entry => RuleSetIds(entry))
            .Where(id => !newHeaders.Contains(id)).ToHashSet();
        bool published = db.RuleSets.IgnoreQueryFilters().AsNoTracking()
            .Any(set => ids.Contains(set.Id)
                && (set.Status == RuleSetStatuses.Active || set.Status == RuleSetStatuses.Closed));
        if (published)
        {
            throw new InvalidOperationException("Published rule rows cannot be changed; publish a successor revision.");
        }
    }

    private static IEnumerable<int> RuleSetIds(EntityEntry entry)
    {
        PropertyEntry property = entry.Property("RuleSetId");
        yield return (int)property.CurrentValue!;
        if (entry.State != EntityState.Added)
        {
            yield return (int)property.OriginalValue!;
        }
    }
}
