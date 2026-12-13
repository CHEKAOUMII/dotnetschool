using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using CycleProfileAssignment = Pencil2.Domain.Lookups.CycleProfileAssignment;

namespace Pencil2.Infrastructure.Data.StageRules;

internal static class RuleRevisionPublisher
{
    internal static async Task<T> InTransactionAsync<T>(
        Pencil2DbContext db, Func<Task<T>> work, CancellationToken ct)
    {
        List<TrackedSnapshot> tracked = db.ChangeTracker.Entries()
            .Select(entry => new TrackedSnapshot(entry)).ToList();
        var confirmedWrites = db.ConfirmedWrites.ToArray();
        var profileCorrectionPlans = db.ProfileCorrectionPlans.ToArray();
        var affiliationCorrectionPlans = db.AffiliationCorrectionPlans.ToArray();
        var assignmentCorrectionPlans = db.AssignmentCorrectionPlans.ToArray();
        var studentFileCorrectionPlans = db.StudentFileCorrectionPlans.ToArray();
        var gradeTeacherCorrectionPlans = db.GradeTeacherCorrectionPlans.ToArray();
        var studentMovementCorrectionPlans = db.StudentMovementCorrectionPlans.ToArray();
        IDbContextTransaction? owned = db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(ct) : null;
        IDbContextTransaction transaction = owned ?? db.Database.CurrentTransaction!;
        string savepoint = "rule_" + Guid.NewGuid().ToString("N");
        if (owned is null)
        {
            await transaction.CreateSavepointAsync(savepoint, ct);
        }

        try
        {
            T value = await work();
            if (owned is not null)
            {
                db.RequireValidCorrections();
                await owned.CommitAsync(ct);
            }
            else
            {
                await transaction.ReleaseSavepointAsync(savepoint, ct);
            }

            return value;
        }
        catch (Exception failure)
        {
            try
            {
                if (owned is not null)
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                }
                else
                {
                    await transaction.RollbackToSavepointAsync(savepoint, CancellationToken.None);
                    await transaction.ReleaseSavepointAsync(savepoint, CancellationToken.None);
                }
            }
            catch (Exception rollbackFailure)
            {
                throw new AggregateException("Rule publication and rollback both failed.", failure, rollbackFailure);
            }
            finally
            {
                RestoreTracker(db, tracked);
                db.ConfirmedWrites.Clear();
                db.ConfirmedWrites.UnionWith(confirmedWrites);
                db.ProfileCorrectionPlans.Clear();
                db.ProfileCorrectionPlans.AddRange(profileCorrectionPlans);
                db.AffiliationCorrectionPlans.Clear();
                db.AffiliationCorrectionPlans.AddRange(affiliationCorrectionPlans);
                db.AssignmentCorrectionPlans.Clear();
                db.AssignmentCorrectionPlans.AddRange(assignmentCorrectionPlans);
                db.StudentFileCorrectionPlans.Clear();
                db.StudentFileCorrectionPlans.AddRange(studentFileCorrectionPlans);
                db.GradeTeacherCorrectionPlans.Clear();
                db.GradeTeacherCorrectionPlans.AddRange(gradeTeacherCorrectionPlans);
                db.StudentMovementCorrectionPlans.Clear();
                db.StudentMovementCorrectionPlans.AddRange(studentMovementCorrectionPlans);
            }

            throw;
        }
        finally
        {
            db.RuleCloneRows.Clear();
            if (owned is not null)
            {
                await owned.DisposeAsync();
            }
        }
    }

    internal static async Task<RuleSet> CreateDraftAsync(
        Pencil2DbContext db, RuleSet template, CancellationToken ct)
    {
        if (db.Database.IsNpgsql())
        {
            // Serialize revision allocation and publication inside the existing transaction.
            await PostgresAdvisoryLocks.AcquireRulePublicationLockAsync(db, template.SchoolYear, ct);
        }

        int? maxRevision = await db.RuleSets.IgnoreQueryFilters()
            .Where(set => set.SchoolYear == template.SchoolYear)
            .MaxAsync(set => (int?)set.Revision, ct);
        template.Revision = checked((maxRevision ?? 0) + 1);
        template.Status = "draft";
        if (RuleCorrectionPlan.Current is not null && RulePackageCorrectionPlan.Current is not null)
        {
            throw new InvalidOperationException("Only one rule successor plan may be active.");
        }

        RuleCorrectionPlan.Current?.BindDraft(db, template);
        RulePackageCorrectionPlan.Current?.BindDraft(db, template);
        db.RuleSets.Add(template);
        await db.SaveChangesAsync(ct);
        return template;
    }

    internal static async Task<RuleSet> CloneDraftAsync(
        Pencil2DbContext db, RuleSet previous, string actor, string reason, CancellationToken ct)
    {
        RuleSet draft = await CreateDraftAsync(db, new RuleSet
        {
            SchoolYear = previous.SchoolYear,
            CreatedBy = actor,
            Reason = reason,
            SeedVersion = previous.SeedVersion,
        }, ct);
        List<CoefficientRule> coefficients = await db.CoefficientRules.IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.RuleSetId == previous.Id).ToListAsync(ct);
        List<ExamCountRule> counts = await db.ExamCountRules.IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.RuleSetId == previous.Id).ToListAsync(ct);
        List<SubjectWeightRule> weights = await db.SubjectWeightRules.IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.RuleSetId == previous.Id).ToListAsync(ct);
        List<RuleCyclePolicy> policies = await db.Set<RuleCyclePolicy>().IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.RuleSetId == previous.Id).ToListAsync(ct);
        foreach (CoefficientRule row in coefficients)
        {
            row.Id = 0;
            row.RuleSetId = draft.Id;
            db.RuleCloneRows.Add(row);
            db.CoefficientRules.Add(row);
        }

        foreach (ExamCountRule row in counts)
        {
            row.Id = 0;
            row.RuleSetId = draft.Id;
            db.RuleCloneRows.Add(row);
            db.ExamCountRules.Add(row);
        }

        foreach (SubjectWeightRule row in weights)
        {
            row.Id = 0;
            row.RuleSetId = draft.Id;
            db.RuleCloneRows.Add(row);
            db.SubjectWeightRules.Add(row);
        }

        foreach (RuleCyclePolicy row in policies)
        {
            row.Id = 0;
            row.RuleSetId = draft.Id;
            db.RuleCloneRows.Add(row);
            db.Set<RuleCyclePolicy>().Add(row);
        }

        await db.SaveChangesAsync(ct);
        db.RuleCloneRows.Clear();
        return draft;
    }

    internal static async Task PublishAsync(
        Pencil2DbContext db, RuleSet draft, RuleSet? previous, CancellationToken ct)
    {
        if (previous is not null)
        {
            RuleSet current = await db.RuleSets.SingleAsync(set => set.Id == previous.Id, ct);
            if (current.Status != RuleSetStatuses.Active)
            {
                throw new InvalidOperationException("The rule revision is no longer active.");
            }

            current.Status = RuleSetStatuses.Closed;
            if (db.Database.IsNpgsql())
            {
                // A partial unique index is checked after each statement. Release the
                // predecessor's key before activating the draft in this transaction.
                await db.SaveChangesAsync(ct);
            }

            List<CycleProfileAssignment> assignments = await db.CycleProfileAssignments
                .Where(row => row.SchoolYear == draft.SchoolYear && row.RuleSetId == current.Id)
                .ToListAsync(ct);
            foreach (CycleProfileAssignment assignment in assignments)
            {
                assignment.RuleSetId = draft.Id;
            }
        }

        draft.Status = RuleSetStatuses.Active;
        await db.SaveChangesAsync(ct);
    }

    private static void RestoreTracker(Pencil2DbContext db, List<TrackedSnapshot> tracked)
    {
        HashSet<object> original = tracked.Select(snapshot => snapshot.Entry.Entity).ToHashSet();
        foreach (EntityEntry entry in db.ChangeTracker.Entries().ToList())
        {
            if (!original.Contains(entry.Entity))
            {
                entry.State = EntityState.Detached;
            }
        }

        foreach (TrackedSnapshot snapshot in tracked)
        {
            snapshot.Restore();
        }
    }

    private sealed class TrackedSnapshot
    {
        private readonly EntityState _state;
        private readonly PropertyValues _current;
        private readonly PropertyValues _original;
        private readonly HashSet<string> _modified;
        private readonly HashSet<string> _temporary;

        internal TrackedSnapshot(EntityEntry entry)
        {
            Entry = entry;
            _state = entry.State;
            _current = entry.CurrentValues.Clone();
            _original = entry.OriginalValues.Clone();
            _modified = entry.Properties.Where(property => property.IsModified)
                .Select(property => property.Metadata.Name).ToHashSet();
            _temporary = entry.Properties.Where(property => property.IsTemporary)
                .Select(property => property.Metadata.Name).ToHashSet();
        }

        internal EntityEntry Entry { get; }

        internal void Restore()
        {
            Entry.State = _state;
            Entry.CurrentValues.SetValues(_current);
            Entry.OriginalValues.SetValues(_original);
            foreach (PropertyEntry property in Entry.Properties.Where(property => _temporary.Contains(property.Metadata.Name)))
            {
                property.IsTemporary = true;
            }
            if (_state == EntityState.Modified)
            {
                foreach (PropertyEntry property in Entry.Properties)
                {
                    property.IsModified = _modified.Contains(property.Metadata.Name);
                }
            }
        }
    }
}
