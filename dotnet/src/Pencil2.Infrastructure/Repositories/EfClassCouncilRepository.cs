using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Councils;
using Pencil2.Domain.Common;
using Pencil2.Domain.Councils;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

public sealed class EfClassCouncilRepository : IClassCouncilRepository, IClassCouncilDecisionSummaryReader
{
    private readonly AmbientDbScope _db;

    public EfClassCouncilRepository(IDbContextFactory<Pencil2DbContext> factory, AmbientDbScope? ambient = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _db = ambient ?? new AmbientDbScope(factory);
    }

    public async Task<IReadOnlyList<ClassCouncilDecision>> ListByScopeAsync(
        string schoolYear,
        string cycleCode,
        string termCode,
        string? sectionCode = null,
        bool includeSuperseded = false,
        CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;

        IQueryable<ClassCouncilDecision> query = db.Set<ClassCouncilDecision>()
            .AsNoTracking()
            .Where(d => d.SchoolYear == schoolYear && d.CycleCode == cycleCode && d.TermCode == termCode);

        if (!string.IsNullOrWhiteSpace(sectionCode))
        {
            string section = sectionCode.Trim();
            query = query.Where(d => d.SectionCode == section);
        }

        if (!includeSuperseded)
        {
            query = query.Where(d => d.IsCurrent);
        }

        return await query
            .OrderBy(d => d.SectionCode)
            .ThenBy(d => d.StudentCode)
            .ThenByDescending(d => d.Revision)
            .ToListAsync(ct)
            .ConfigureAwait(false);
    }

    public async Task<ClassCouncilDecision?> GetCurrentAsync(
        string schoolYear,
        string cycleCode,
        string termCode,
        string studentCode,
        CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        return await lease.Context.Set<ClassCouncilDecision>()
            .AsNoTracking()
            .FirstOrDefaultAsync(
                d => d.SchoolYear == schoolYear
                     && d.CycleCode == cycleCode
                     && d.TermCode == termCode
                     && d.StudentCode == studentCode
                     && d.IsCurrent,
                ct)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ClassCouncilDecision>> ListHistoryForStudentsAsync(
        IReadOnlyCollection<string> studentCodes,
        string cycleCode,
        CancellationToken ct = default)
    {
        if (studentCodes.Count == 0)
        {
            return [];
        }

        string[] codes = studentCodes.Where(c => !string.IsNullOrWhiteSpace(c)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        await using DbContextLease lease = _db.Lease();
        return await lease.Context.Set<ClassCouncilDecision>()
            .AsNoTracking()
            .Where(d => d.CycleCode == cycleCode && codes.Contains(d.StudentCode))
            .OrderByDescending(d => d.SchoolYear)
            .ThenByDescending(d => d.Revision)
            .ToListAsync(ct)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<Student>> ListEnrollmentsForStudentsAsync(
        IReadOnlyCollection<string> studentCodes,
        string cycleCode,
        CancellationToken ct = default)
    {
        if (studentCodes.Count == 0)
        {
            return [];
        }

        string[] codes = studentCodes.Where(c => !string.IsNullOrWhiteSpace(c)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        await using DbContextLease lease = _db.Lease();
        return await lease.Context.Students
            .AsNoTracking()
            .Where(s => s.CycleCode == cycleCode && codes.Contains(s.Code))
            .OrderByDescending(s => s.SchoolYear)
            .ToListAsync(ct)
            .ConfigureAwait(false);
    }

    public async Task<ClassCouncilDecision> UpsertDraftAsync(
        ClassCouncilDecision draft,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(draft);

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;

        ClassCouncilDecision? existing = await db.Set<ClassCouncilDecision>()
            .FirstOrDefaultAsync(
                d => d.SchoolYear == draft.SchoolYear
                     && d.CycleCode == draft.CycleCode
                     && d.TermCode == draft.TermCode
                     && d.StudentCode == draft.StudentCode
                     && d.IsCurrent,
                ct)
            .ConfigureAwait(false);

        if (existing is null)
        {
            db.Set<ClassCouncilDecision>().Add(draft);
        }
        else
        {
            if (existing.Status == ClassCouncilDecisionStatus.Approved)
            {
                throw new BusinessRuleException(
                    "لا يمكن تعديل قرار مجلس القسم بعد اعتماده؛ استخدم إجراء المراجعة الموثقة.",
                    "CLASS_COUNCIL_ALREADY_APPROVED");
            }

            CopyMutableDraftFields(existing, draft);
            draft = existing;
        }

        try
        {
            using (AuditSaveChangesInterceptor.WithReason(draft.OverrideReason ?? draft.CouncilNote))
            {
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
            }
            return draft;
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new BusinessRuleException("تم تعديل قرار التلميذ في جلسة أخرى؛ أعد التحميل ثم حاول مجدداً.", "CONCURRENT_CHANGE", ex);
        }
        catch (DbUpdateException ex) when (DbFailureClassifier.ClassifyChain(ex) is DbFailure.Duplicate or DbFailure.ConcurrentChange)
        {
            throw new BusinessRuleException("تم تعديل قرار التلميذ في جلسة أخرى؛ أعد التحميل ثم حاول مجدداً.", "CONCURRENT_CHANGE", ex);
        }
    }

    public async Task ApproveBatchAsync(
        IReadOnlyList<ClassCouncilDecision> decisionsToApprove,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(decisionsToApprove);
        if (decisionsToApprove.Count == 0)
        {
            return;
        }

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;

        Dictionary<(string SchoolYear, string? CycleCode, string TermCode, string StudentCode), ClassCouncilDecision> existingByKey = new();
        foreach (var group in decisionsToApprove.GroupBy(d => (d.SchoolYear, d.CycleCode, d.TermCode)))
        {
            HashSet<string> codes = group.Select(d => d.StudentCode).ToHashSet(StringComparer.Ordinal);
            List<ClassCouncilDecision> matches = await db.Set<ClassCouncilDecision>()
                .Where(d => d.SchoolYear == group.Key.SchoolYear
                    && d.CycleCode == group.Key.CycleCode
                    && d.TermCode == group.Key.TermCode
                    && codes.Contains(d.StudentCode)
                    && d.IsCurrent)
                .ToListAsync(ct)
                .ConfigureAwait(false);
            foreach (ClassCouncilDecision match in matches)
            {
                existingByKey.TryAdd((match.SchoolYear, match.CycleCode, match.TermCode, match.StudentCode), match);
            }
        }

        foreach (ClassCouncilDecision item in decisionsToApprove)
        {
            if (!existingByKey.TryGetValue(
                    (item.SchoolYear, item.CycleCode, item.TermCode, item.StudentCode),
                    out ClassCouncilDecision? existing))
            {
                db.Set<ClassCouncilDecision>().Add(item);
                continue;
            }

            if (existing.Status == ClassCouncilDecisionStatus.Approved)
            {
                throw new BusinessRuleException(
                    $"قرار التلميذ {existing.StudentName} معتمد مسبقاً.",
                    "CLASS_COUNCIL_ALREADY_APPROVED");
            }

            CopyMutableDraftFields(existing, item);
            existing.Status = ClassCouncilDecisionStatus.Approved;
            existing.ApprovedByUserId = item.ApprovedByUserId;
            existing.ApprovedByName = item.ApprovedByName;
            existing.ApprovedAt = item.ApprovedAt;
        }

        try
        {
            using (AuditSaveChangesInterceptor.WithReason("اعتماد قرارات مجلس القسم"))
            {
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
            }
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new BusinessRuleException("تم تعديل أحد قرارات المجلس في جلسة أخرى؛ أعد التحميل قبل الاعتماد.", "CONCURRENT_CHANGE", ex);
        }
        catch (DbUpdateException ex) when (DbFailureClassifier.ClassifyChain(ex) is DbFailure.Duplicate or DbFailure.ConcurrentChange)
        {
            throw new BusinessRuleException("تم تعديل أحد قرارات المجلس في جلسة أخرى؛ أعد التحميل قبل الاعتماد.", "CONCURRENT_CHANGE", ex);
        }
    }

    public async Task<ClassCouncilDecision> SupersedeAndCreateRevisionAsync(
        int approvedDecisionId,
        ClassCouncilDecision newRevision,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(newRevision);

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;

        ClassCouncilDecision? current = await db.Set<ClassCouncilDecision>()
            .FirstOrDefaultAsync(d => d.Id == approvedDecisionId, ct)
            .ConfigureAwait(false);

        if (current is null || current.Status != ClassCouncilDecisionStatus.Approved || !current.IsCurrent)
        {
            throw new BusinessRuleException("تم تعديل القرار المعتمد في جلسة أخرى؛ أعد التحميل.", "CONCURRENT_CHANGE");
        }

        current.Status = ClassCouncilDecisionStatus.Superseded;
        current.IsCurrent = false;

        newRevision.SupersedesDecisionId = current.Id;
        newRevision.Revision = current.Revision + 1;
        newRevision.IsCurrent = true;
        db.Set<ClassCouncilDecision>().Add(newRevision);

        try
        {
            using (AuditSaveChangesInterceptor.WithReason(newRevision.RevisionReason))
            {
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
            }
            return newRevision;
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new BusinessRuleException("تم تعديل القرار المعتمد في جلسة أخرى؛ أعد التحميل.", "CONCURRENT_CHANGE", ex);
        }
        catch (DbUpdateException ex) when (DbFailureClassifier.ClassifyChain(ex) is DbFailure.Duplicate or DbFailure.ConcurrentChange)
        {
            throw new BusinessRuleException("تم تعديل القرار المعتمد في جلسة أخرى؛ أعد التحميل.", "CONCURRENT_CHANGE", ex);
        }
    }

    public async Task<IReadOnlyDictionary<string, StudentCouncilDecisionSummary>> ListApprovedByYearAsync(
        string schoolYear,
        string cycleCode,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(schoolYear) || string.IsNullOrWhiteSpace(cycleCode))
        {
            return new Dictionary<string, StudentCouncilDecisionSummary>(StringComparer.OrdinalIgnoreCase);
        }

        await using DbContextLease lease = _db.Lease();
        List<ClassCouncilDecision> rows = await lease.Context.Set<ClassCouncilDecision>()
            .AsNoTracking()
            .Where(d => d.SchoolYear == schoolYear
                        && d.CycleCode == cycleCode
                        && d.IsCurrent
                        && d.Status == ClassCouncilDecisionStatus.Approved)
            .OrderByDescending(d => d.TermCode)
            .ThenByDescending(d => d.Revision)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var map = new Dictionary<string, StudentCouncilDecisionSummary>(StringComparer.OrdinalIgnoreCase);
        foreach (ClassCouncilDecision row in rows)
        {
            if (map.ContainsKey(row.StudentCode))
            {
                continue;
            }

            map[row.StudentCode] = new StudentCouncilDecisionSummary(
                row.StudentCode,
                row.TermCode,
                row.DecisionCode ?? string.Empty,
                row.DecisionLabel,
                row.Status,
                row.ApprovedAt);
        }

        return map;
    }

    private static void CopyMutableDraftFields(ClassCouncilDecision target, ClassCouncilDecision source)
    {
        target.StudentId = source.StudentId;
        target.StudentName = source.StudentName;
        target.SectionCode = source.SectionCode;
        target.LevelCode = source.LevelCode;
        target.RuleSetId = source.RuleSetId;
        target.RuleRevision = source.RuleRevision;
        target.Algorithm = source.Algorithm;
        target.ReferenceDate = source.ReferenceDate;
        target.ReferenceDateSource = source.ReferenceDateSource;
        target.ReferenceDateLabel = source.ReferenceDateLabel;
        target.Term1Average = source.Term1Average;
        target.Term2Average = source.Term2Average;
        target.GeneralAverage = source.GeneralAverage;
        target.ClassRank = source.ClassRank;
        target.ClassCohortSize = source.ClassCohortSize;
        target.IsClassTie = source.IsClassTie;
        target.LevelRank = source.LevelRank;
        target.LevelCohortSize = source.LevelCohortSize;
        target.IsLevelTie = source.IsLevelTie;
        target.Mention = source.Mention;
        target.Comment = source.Comment;
        target.PassingText = source.PassingText;
        target.IsProvisional = source.IsProvisional;
        target.MissingDataSummary = source.MissingDataSummary;
        target.SuggestedDecisionCode = source.SuggestedDecisionCode;
        target.SuggestedDecisionLabel = source.SuggestedDecisionLabel;
        target.DecisionCode = source.DecisionCode;
        target.DecisionLabel = source.DecisionLabel;
        target.IsOverride = source.IsOverride;
        target.OverrideReason = source.OverrideReason;
        target.CouncilNote = source.CouncilNote;
        target.InputSnapshotHash = source.InputSnapshotHash;
        target.SnapshotJson = source.SnapshotJson;
        target.SnapshotHash = source.SnapshotHash;
        target.ReviewedByUserId = source.ReviewedByUserId;
        target.ReviewedByName = source.ReviewedByName;
        target.ReviewedAt = source.ReviewedAt;
    }
}
