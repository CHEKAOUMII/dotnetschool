using Pencil2.Application.Timetable;
// Pencil2 — EF implementation of IGradeStore (Pencil2.Application.Grades).
// Ports main/repos/grades.js (listByYear, listPaginated, getByStudentCode,
// getZeroStudents, saveOne, saveBulk, deleteByYear): every read is partitioned by
// (school_year, cycle_code) and no-tracked; writes resolve the student owner first
// (main/repos/student-cycle.js resolveStudentForCycle: unknown code → Arabic error,
// foreign cycle → refused) and upsert on the legacy key
// (student_code, subject, semester, school_year) restricted to the owner's cycle.
// Grades carry no soft-delete columns (legacy grades.js deletes hard), so
// DeleteAsync removes the row; `actor`/`reason` are accepted for port parity.
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Pencil2.Application.Grades;
using Pencil2.Application.Students;
using Pencil2.Application.Grading;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

public sealed class EfGradeStore : IGradeStore
{
    private readonly AmbientDbScope _db;

    public EfGradeStore(IDbContextFactory<Pencil2DbContext> factory, AmbientDbScope? ambient = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _db = ambient ?? new AmbientDbScope(factory);
    }

    public async Task<GradePage> ListAsync(GradeFilter filter, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        // Legacy normalizePagination (main/ipc/validation.js): page ≥ 1,
        // pageSize clamped to 1..500 (default 20).
        int page = Math.Max(1, filter.Page);
        int pageSize = Math.Clamp(filter.PageSize < 1 ? 20 : filter.PageSize, 1, 500);

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        IQueryable<GradeRecord> query = Base(context, filter.SchoolYear, filter.CycleCode);
        if (!string.IsNullOrWhiteSpace(filter.ClassName))
        {
            string className = filter.ClassName.Trim();
            query = query.Where(g => g.Section == className);
        }

        if (!string.IsNullOrWhiteSpace(filter.Subject))
        {
            string subject = filter.Subject.Trim();
            query = query.Where(g => g.Subject == subject);
        }

        if (!string.IsNullOrWhiteSpace(filter.Semester))
        {
            // Legacy compares CAST(g.semester AS TEXT) to the trimmed filter text.
            string semester = filter.Semester.Trim();
            query = query.Where(g => g.Semester == semester);
        }

        int total = await query.CountAsync(ct).ConfigureAwait(false);
        List<GradeRecord> rows = await query
            .OrderBy(g => g.Section)
            .ThenBy(g => g.StudentCode)
            .ThenBy(g => g.Subject)
            .ThenBy(g => g.Semester)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct).ConfigureAwait(false);
        return new GradePage { Total = total, Rows = rows };
    }

    public async Task<IReadOnlyList<GradeRecord>> ListByYearAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        return await Base(lease.Context, schoolYear, cycleCode)
            .OrderBy(g => g.Section)
            .ThenBy(g => g.StudentCode)
            .ThenBy(g => g.Subject)
            .ThenBy(g => g.Semester)
            .ToListAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Complete scoped read for results calculation: no paging, so no 500-row clamp.
    /// Without a section it reuses the year-and-cycle read; with a section it filters
    /// in the database with the same trimmed, exact-match scope as <see cref="ListAsync"/>.
    /// The total in scope is returned next to the rows so callers can fail closed on a
    /// partial load.
    /// </summary>
    public async Task<GradePage> ListScopedAsync(
        string schoolYear, string cycleCode, string? section, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(section))
        {
            IReadOnlyList<GradeRecord> all =
                await ListByYearAsync(schoolYear, cycleCode, ct).ConfigureAwait(false);
            return new GradePage { Total = all.Count, Rows = all };
        }

        string className = section.Trim();
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        IQueryable<GradeRecord> query = Base(context, schoolYear, cycleCode)
            .Where(g => g.Section == className);

        int total = await query.CountAsync(ct).ConfigureAwait(false);
        List<GradeRecord> rows = await query
            .OrderBy(g => g.Section)
            .ThenBy(g => g.StudentCode)
            .ThenBy(g => g.Subject)
            .ThenBy(g => g.Semester)
            .ToListAsync(ct).ConfigureAwait(false);
        return new GradePage { Total = total, Rows = rows };
    }

    public async Task<int> CountAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        return await Base(lease.Context, schoolYear, cycleCode)
            .CountAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<GradeRecord>> ListByStudentAsync(
        string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        // Legacy getByStudentCode: trimmed code, ordered by subject, semester.
        string code = (studentCode ?? string.Empty).Trim();
        await using DbContextLease lease = _db.Lease();
        return await Base(lease.Context, schoolYear, cycleCode)
            .Where(g => g.StudentCode == code)
            .OrderBy(g => g.Subject)
            .ThenBy(g => g.Semester)
            .ToListAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<GradeImportCell>> ListImportCellsAsync(
        string schoolYear,
        string cycleCode,
        IReadOnlyCollection<string> studentCodes,
        string subjectCode,
        string semester,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(studentCodes);
        List<string> codes = [.. studentCodes
            .Select(code => (code ?? string.Empty).Trim())
            .Where(code => code.Length > 0)
            .Distinct(StringComparer.Ordinal)];
        if (codes.Count == 0 || string.IsNullOrWhiteSpace(subjectCode) || string.IsNullOrWhiteSpace(semester))
        {
            return Array.Empty<GradeImportCell>();
        }

        await using DbContextLease lease = _db.Lease();
        List<GradeRecord> rows = await Base(lease.Context, schoolYear, cycleCode)
            .Where(g => codes.Contains(g.StudentCode) && g.Semester == semester)
            .OrderBy(g => g.Id)
            .ToListAsync(ct).ConfigureAwait(false);

        string target = subjectCode.Trim();
        var cells = new List<GradeImportCell>();
        foreach (ResolvedRow row in ResolveRows(rows))
        {
            if (row.Code is null
                || row.Assessment is null
                || !string.Equals(row.Code, target, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            cells.Add(new GradeImportCell(
                row.Row.Id,
                row.Row.StudentCode,
                row.Assessment,
                row.Row.Grade,
                row.Row.Absence));
        }

        return cells;
    }

    public async Task<IReadOnlyList<GradeRecord>> ListZeroGradesAsync(
        GradeFilter filter, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        // Legacy getZeroStudents page clamp: pageSize 5..200 (default 25), page ≥ 1.
        int page = Math.Max(1, filter.Page);
        int requested = filter.PageSize < 1 ? 25 : filter.PageSize;
        int pageSize = Math.Clamp(Math.Clamp(requested, 5, 200), 1, 200);

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        // CAST(g.grade AS REAL) = 0 — NULL grades never match (same in SQL).
        IQueryable<GradeRecord> query = Base(context, filter.SchoolYear, filter.CycleCode)
            .Where(g => g.Grade == 0);
        if (!string.IsNullOrWhiteSpace(filter.ClassName))
        {
            string className = filter.ClassName.Trim();
            query = query.Where(g => g.Section == className);
        }

        if (!string.IsNullOrWhiteSpace(filter.Semester))
        {
            string semester = filter.Semester.Trim();
            query = query.Where(g => g.Semester == semester);
        }

        return await query
            .OrderBy(g => g.Section)
            .ThenBy(g => g.StudentCode)
            .ThenBy(g => g.Subject)
            .ThenBy(g => g.Semester)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<GradeRecord>> ListUnresolvedTeacherAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        return await Base(lease.Context, schoolYear, cycleCode)
            .Where(g => (g.TeacherId == null || g.TeacherId <= 0)
                && g.TeacherName != null && g.TeacherName != "")
            .OrderBy(g => g.TeacherName)
            .ThenBy(g => g.Subject)
            .ThenBy(g => g.Section)
            .ToListAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<GradeRecord>> ResolveTeacherAsync(
        ResolveGradeTeacherRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        string teacherName = request.TeacherName.Trim();
        string subject = request.Subject.Trim();
        string? section = string.IsNullOrWhiteSpace(request.Section) ? null : request.Section.Trim();

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        IQueryable<GradeRecord> query = context.Set<GradeRecord>()
            .Where(g => g.SchoolYear == request.SchoolYear
                && g.CycleCode == request.CycleCode
                && (g.TeacherId == null || g.TeacherId <= 0)
                && g.TeacherName != null
                && g.TeacherName.Trim() == teacherName
                && g.Subject.Trim() == subject);
        if (section is not null)
        {
            query = query.Where(g => g.Section != null && g.Section.Trim() == section);
        }

        List<GradeRecord> rows = await query.ToListAsync(ct).ConfigureAwait(false);
        foreach (GradeRecord row in rows)
        {
            row.TeacherId = request.TeacherId;
            row.TeacherName = request.CanonicalTeacherName;
            row.TeacherResolution = "resolved";
        }

        if (rows.Count > 0)
        {
            await context.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        return rows;
    }

    public async Task<IReadOnlyList<GradeRecord>> PreviewReassignmentAsync(
        ReassignGradeTeacherRequest request, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        return await QueryReassignmentCandidatesAsync(lease.Context, request, ct).ConfigureAwait(false);
    }

    public async Task<bool> IsTeacherEligibleForCycleAsync(
        int teacherId, string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        EligibleTeacherMatch? match = await TeacherCycleEligibilityQueries
            .FindActiveAffiliatedTeacherAsync(lease.Context, teacherId, schoolYear, cycleCode, ct)
            .ConfigureAwait(false);
        return match is not null;
    }

    public async Task<ReassignGradeTeacherResult> ReassignTeacherAsync(
        ReassignGradeTeacherRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.NewTeacherId is not > 0
            || string.IsNullOrWhiteSpace(request.SchoolYear)
            || string.IsNullOrWhiteSpace(request.CycleCode))
        {
            throw new GradeReassignmentConcurrencyException(
                "The target teacher is no longer active or affiliated with this education cycle in this school year. Renewed review required.");
        }

        if (request.ExpectedGradeIds is null || request.ExpectedGradeIds.Count == 0)
        {
            throw new GradeReassignmentConcurrencyException(
                "Grade reassignment requires previewed grade record IDs. Renewed review required.");
        }

        var expectedIds = new HashSet<int>();
        foreach (int expectedId in request.ExpectedGradeIds)
        {
            if (expectedId <= 0 || !expectedIds.Add(expectedId))
            {
                throw new GradeReassignmentConcurrencyException(
                    "Grade reassignment previewed grade record IDs are invalid or duplicated. Renewed review required.");
            }
        }

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;

        EligibleTeacherMatch? targetMatch = await TeacherCycleEligibilityQueries
            .FindActiveAffiliatedTeacherAsync(
                context,
                request.NewTeacherId.Value,
                request.SchoolYear,
                request.CycleCode,
                ct)
            .ConfigureAwait(false);
        if (targetMatch is null)
        {
            throw new GradeReassignmentConcurrencyException(
                "The target teacher is no longer active or affiliated with this education cycle in this school year. Renewed review required.");
        }

        Teacher target = targetMatch.Value.Teacher;
        List<GradeRecord> matched = await QueryReassignmentCandidatesAsync(context, request, ct, trackChanges: true).ConfigureAwait(false);

        var matchedIds = new HashSet<int>(matched.Select(r => r.Id));
        if (!matchedIds.SetEquals(expectedIds))
        {
            throw new GradeReassignmentConcurrencyException(
                $"Grade reassignment preview is stale: expected {expectedIds.Count} matching records, but found {matchedIds.Count}. Renewed review required.");
        }

        // Re-check expected old teacher identities on all matching rows
        foreach (GradeRecord row in matched)
        {
            if (request.ExpectedOldTeacherId.HasValue && request.ExpectedOldTeacherId.Value > 0)
            {
                if (row.TeacherId is > 0 && row.TeacherId.Value != request.ExpectedOldTeacherId.Value)
                {
                    throw new GradeReassignmentConcurrencyException(
                        $"Grade record {row.Id} teacher identity drifted since preview: actual teacher ID {row.TeacherId}, expected {request.ExpectedOldTeacherId.Value}. Renewed review required.");
                }
            }

            // Update ONLY teacher metadata. NEVER touch marks, absence values, student IDs, or unselected records!
            row.TeacherId = request.NewTeacherId;
            row.TeacherName = target.FullName;
            row.TeacherResolution = request.NewTeacherResolution ?? "resolved";
            row.UpdatedAt = DateTime.UtcNow;
        }

        if (matched.Count > 0)
        {
            await context.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        return new ReassignGradeTeacherResult(
            TotalMatched: matched.Count,
            UpdatedCount: matched.Count,
            UpdatedGradeIds: matched.Select(r => r.Id).ToList());
    }

    private static async Task<List<GradeRecord>> QueryReassignmentCandidatesAsync(
        Pencil2DbContext context,
        ReassignGradeTeacherRequest request,
        CancellationToken ct,
        bool trackChanges = false)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.SchoolYear)
            || string.IsNullOrWhiteSpace(request.CycleCode)
            || string.IsNullOrWhiteSpace(request.ClassName)
            || string.IsNullOrWhiteSpace(request.Subject)
            || request.Semesters is null
            || request.Semesters.Count == 0)
        {
            return [];
        }

        var semesterStrings = request.Semesters
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (semesterStrings.Count == 0)
        {
            return [];
        }

        string className = request.ClassName.Trim();

        IQueryable<GradeRecord> query = Base(context, request.SchoolYear, request.CycleCode);
        if (trackChanges)
        {
            query = query.AsTracking();
        }
        List<GradeRecord> rawRows = await query
            .Where(g => g.Section == className && g.Semester != null && semesterStrings.Contains(g.Semester))
            .ToListAsync(ct).ConfigureAwait(false);

        if (rawRows.Count == 0)
        {
            return [];
        }

        string? requestedCanonicalCode = SubjectCatalog.ResolveCode(request.Subject)
            ?? MassarSubjectAliases.ResolveCode(request.Subject);
        string? requestedCanonicalLabel = requestedCanonicalCode is not null
            ? SubjectCatalog.GetLabel(requestedCanonicalCode)
            : null;
        string requestedSubjectTrimmed = request.Subject.Trim();

        var attributableCodes = request.AttributableStudentCodes != null && request.AttributableStudentCodes.Count > 0
            ? new HashSet<string>(request.AttributableStudentCodes.Select(c => (c ?? string.Empty).Trim()), StringComparer.OrdinalIgnoreCase)
            : null;

        string? expectedOldNameNormalized = !string.IsNullOrWhiteSpace(request.ExpectedOldTeacherName)
            ? LookupNormalizer.Normalize(request.ExpectedOldTeacherName)
            : null;

        var matched = new List<GradeRecord>();
        foreach (GradeRecord row in rawRows)
        {
            // 1. Subject match
            bool subjectMatched = false;
            if (!string.IsNullOrWhiteSpace(row.SubjectCode))
            {
                string rowCode = row.SubjectCode.Trim();
                if (requestedCanonicalCode is not null && string.Equals(rowCode, requestedCanonicalCode, StringComparison.OrdinalIgnoreCase))
                {
                    subjectMatched = true;
                }
                else if (string.Equals(rowCode, requestedSubjectTrimmed, StringComparison.OrdinalIgnoreCase))
                {
                    subjectMatched = true;
                }
            }

            if (!subjectMatched && !string.IsNullOrWhiteSpace(row.Subject))
            {
                string baseSubject = SubjectAveraging.BaseSubject(row.Subject);
                string? rowSubjectCode = SubjectCatalog.ResolveCode(baseSubject)
                    ?? MassarSubjectAliases.ResolveCode(row.Subject);

                if (requestedCanonicalCode is not null && rowSubjectCode is not null
                    && string.Equals(requestedCanonicalCode, rowSubjectCode, StringComparison.OrdinalIgnoreCase))
                {
                    subjectMatched = true;
                }
                else if (requestedCanonicalLabel is not null
                    && string.Equals(baseSubject, requestedCanonicalLabel, StringComparison.OrdinalIgnoreCase))
                {
                    subjectMatched = true;
                }
                else if (string.Equals(baseSubject, requestedSubjectTrimmed, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(row.Subject.Trim(), requestedSubjectTrimmed, StringComparison.OrdinalIgnoreCase))
                {
                    subjectMatched = true;
                }
            }

            if (!subjectMatched)
            {
                continue;
            }

            // 2. Student attribution match
            if (attributableCodes is not null)
            {
                string studentCode = (row.StudentCode ?? string.Empty).Trim();
                if (!attributableCodes.Contains(studentCode))
                {
                    continue;
                }
            }

            // 3. Old teacher match
            bool teacherMatched = false;
            if (request.ExpectedOldTeacherId.HasValue && request.ExpectedOldTeacherId.Value > 0)
            {
                if (row.TeacherId.HasValue && row.TeacherId.Value == request.ExpectedOldTeacherId.Value)
                {
                    teacherMatched = true;
                }
                else if ((!row.TeacherId.HasValue || row.TeacherId.Value <= 0) && expectedOldNameNormalized is not null && !string.IsNullOrWhiteSpace(row.TeacherName))
                {
                    string rowNameNormalized = LookupNormalizer.Normalize(row.TeacherName);
                    if (string.Equals(rowNameNormalized, expectedOldNameNormalized, StringComparison.Ordinal))
                    {
                        teacherMatched = true;
                    }
                }
            }
            else if (expectedOldNameNormalized is not null)
            {
                if (!string.IsNullOrWhiteSpace(row.TeacherName))
                {
                    string rowNameNormalized = LookupNormalizer.Normalize(row.TeacherName);
                    if (string.Equals(rowNameNormalized, expectedOldNameNormalized, StringComparison.Ordinal))
                    {
                        teacherMatched = true;
                    }
                }
            }
            else
            {
                // If neither was specified, consider matching
                teacherMatched = true;
            }

            if (teacherMatched)
            {
                matched.Add(row);
            }
        }

        return matched;
    }

    public Task SaveAsync(GradeRecord record, string? actor, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        return SaveCoreAsync([record], ct);
    }

    /// <summary>
    /// All-or-nothing sheet save: every student owner is resolved before any write,
    /// then all upserts flush through one SaveChanges (a single implicit SQLite
    /// transaction), so an invalid row can never leave a partial sheet. Legacy
    /// saveBulk SKIPS foreign-cycle rows and reports them; this port refuses the
    /// whole batch instead (the IGradeStore contract, and GradeService already
    /// rejects cross-cycle records upstream — D-RF21), so a caller never loses rows
    /// silently.
    /// </summary>
    public async Task SaveManyAsync(
        IReadOnlyList<GradeRecord> records, string? actor, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(records);
        await SaveCoreAsync(records, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Same all-or-nothing save, returning the inserted/updated cells with their
    /// previous values so the grade importer can build its undo ledger.
    /// </summary>
    public Task<IReadOnlyList<GradeWriteResult>> SaveManyWithResultsAsync(
        IReadOnlyList<GradeRecord> records, string? actor, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(records);
        return SaveCoreAsync(records, ct);
    }

    public async Task<GradeRecord?> FindByIdAsync(int id, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        return await lease.Context.Set<GradeRecord>().AsNoTracking()
            .FirstOrDefaultAsync(g => g.Id == id, ct).ConfigureAwait(false);
    }

    public async Task DeleteAsync(int id, string? actor, string? reason, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        GradeRecord? row = await context.Set<GradeRecord>()
            .FirstOrDefaultAsync(g => g.Id == id, ct).ConfigureAwait(false);
        if (row is null)
        {
            return;
        }

        using (AuditSaveChangesInterceptor.WithReason(reason))
        {
            context.Set<GradeRecord>().Remove(row);
            await context.SaveChangesAsync(ct).ConfigureAwait(false);
        }
    }

    private async Task<IReadOnlyList<GradeWriteResult>> SaveCoreAsync(
        IReadOnlyList<GradeRecord> records, CancellationToken ct)
    {
        return await SaveCoreWithRetryAsync(records, allowRetry: true, ct).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<GradeWriteResult>> SaveCoreWithRetryAsync(
        IReadOnlyList<GradeRecord> records, bool allowRetry, CancellationToken ct)
    {
        if (records.Count == 0)
        {
            return Array.Empty<GradeWriteResult>();
        }

        foreach (GradeRecord record in records)
        {
            ArgumentNullException.ThrowIfNull(record);
        }

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;

        // Phase 1 — resolve every owner in one query before touching any row
        // (all-or-nothing). The active cycle is still the session's, so a record
        // whose cycle disagrees with its student is refused exactly as before.
        List<string> requestedYears = [.. records
            .Select(r => r.SchoolYear)
            .Distinct(StringComparer.Ordinal)];
        List<string> requestedCodes = [.. records
            .Select(r => (r.StudentCode ?? string.Empty).Trim())
            .Distinct(StringComparer.Ordinal)];
        List<OwnerRow> students = await context.Students
            .AsNoTracking()
            .Where(s => requestedYears.Contains(s.SchoolYear) && requestedCodes.Contains(s.Code))
            .OrderBy(s => s.Id)
            .Select(s => new OwnerRow(s.Id, s.Code, s.SchoolYear, s.CycleCode, s.ArchivedAt))
            .ToListAsync(ct).ConfigureAwait(false);
        Dictionary<(string SchoolYear, string Code), OwnerRow> owners = [];
        foreach (OwnerRow student in students)
        {
            owners.TryAdd((student.SchoolYear, student.Code), student);
        }

        // Phase 2 — stamp owners, normalize the cell shape, and stage upserts on a
        // key map so duplicate sheet rows merge (legacy: the second INSERT .. ON
        // CONFLICT updates the first).
        Dictionary<StageKey, GradeRecord> staged = [];
        foreach (GradeRecord record in records)
        {
            string code = (record.StudentCode ?? string.Empty).Trim();
            if (!owners.TryGetValue((record.SchoolYear, code), out OwnerRow? owner))
            {
                throw new StudentValidationException(
                    $"لا يوجد تلميذ بالرمز {code} في السنة الدراسية المحددة");
            }

            if (!string.Equals(owner.CycleCode, record.CycleCode, StringComparison.Ordinal))
            {
                throw new StudentValidationException(
                    $"التلميذ بالرمز {code} لا ينتمي إلى السلك التعليمي النشط");
            }

            if (owner.ArchivedAt is DateTime archivedAt)
            {
                throw RosterArchiveException.ForStudent(owner.Id, owner.Code, archivedAt);
            }

            record.StudentId = owner.Id;
            record.StudentCode = code;
            record.CycleCode = owner.CycleCode;

            string? subjectCode = string.IsNullOrWhiteSpace(record.SubjectCode)
                ? null
                : record.SubjectCode.Trim();
            string? assessment = string.IsNullOrWhiteSpace(record.Assessment)
                ? null
                : record.Assessment.Trim();
            if (subjectCode is null || assessment is null)
            {
                // A half-filled new key stays a legacy-key row; the backfill owns
                // resolving it, and a non-null subject_code would exclude it.
                subjectCode = null;
                assessment = null;
            }

            record.SubjectCode = subjectCode;
            record.Assessment = assessment;
            staged[StageKey.For(record)] = record;
        }

        // Phase 3 — load the existing rows for the staged students/years (reads
        // only), then apply insert/update and flush once.
        List<string> years = [.. records.Select(r => r.SchoolYear).Distinct(StringComparer.Ordinal)];
        List<string> codes = [.. records.Select(r => r.StudentCode).Distinct(StringComparer.Ordinal)];
        List<GradeRecord> existing = await context.Set<GradeRecord>()
            .Where(g => years.Contains(g.SchoolYear) && codes.Contains(g.StudentCode))
            .ToListAsync(ct).ConfigureAwait(false);

        Dictionary<StageKey, GradeRecord> byNewKey = [];
        Dictionary<StageKey, GradeRecord> byLegacyKey = [];
        Dictionary<StageKey, List<GradeRecord>> adoptionCandidates = [];
        foreach (ResolvedRow row in ResolveRows(existing))
        {
            byLegacyKey.TryAdd(StageKey.Legacy(row.Row), row.Row);
            if (row.Code is null || row.Assessment is null)
            {
                continue;
            }

            StageKey cellKey = StageKey.Cell(row.Row.SchoolYear, row.Row.StudentCode, row.Code, row.Assessment, row.Row.Semester);
            if (!string.IsNullOrWhiteSpace(row.Row.SubjectCode) && !string.IsNullOrWhiteSpace(row.Row.Assessment))
            {
                byNewKey.TryAdd(cellKey, row.Row);
                continue;
            }

            if (!adoptionCandidates.TryGetValue(cellKey, out List<GradeRecord>? candidates))
            {
                adoptionCandidates[cellKey] = candidates = [];
            }

            candidates.Add(row.Row);
        }

        List<Write> writes = [];
        foreach (KeyValuePair<StageKey, GradeRecord> entry in staged)
        {
            GradeRecord record = entry.Value;
            GradeRecord? current;
            if (entry.Key.UsesNewKey)
            {
                if (!byNewKey.TryGetValue(entry.Key, out current))
                {
                    if (adoptionCandidates.TryGetValue(entry.Key, out List<GradeRecord>? candidates))
                    {
                        // Adoption must be unambiguous: a collision means the
                        // backfill left several legacy rows for the same cell, so
                        // guessing which one to rewrite would corrupt history.
                        if (candidates.Count > 1)
                        {
                            throw new InvalidOperationException(
                                "More than one stored grade matches the imported cell; the import was refused.");
                        }

                        current = candidates[0];
                    }
                    else
                    {
                        if (record.ExpectedUpdatedAt.HasValue)
                        {
                            // The caller opened an existing record that another
                            // session has since removed.
                            throw Conflict(DeletedInAnotherSessionMessage);
                        }

                        context.Set<GradeRecord>().Add(record);
                        writes.Add(new Write(record, GradeImportChangeActions.Insert, null, null));
                        continue;
                    }
                }
            }
            else if (!byLegacyKey.TryGetValue(entry.Key, out current))
            {
                if (record.ExpectedUpdatedAt.HasValue)
                {
                    // The caller opened an existing record that another
                    // session has since removed.
                    throw Conflict(DeletedInAnotherSessionMessage);
                }

                context.Set<GradeRecord>().Add(record);
                writes.Add(new Write(record, GradeImportChangeActions.Insert, null, null));
                continue;
            }

            if (record.ExpectAbsent)
            {
                // The sheet opened an empty cell; another session created the
                // record in the meantime. Never overwrite it silently.
                throw Conflict(CreatedInAnotherSessionMessage);
            }

            if (record.ExpectedUpdatedAt is { } expected
                && TruncateToMilliseconds(expected) != TruncateToMilliseconds(current.UpdatedAt))
            {
                // The opened revision no longer matches the stored one: another
                // session committed first. Their value must remain.
                throw Conflict(ModifiedInAnotherSessionMessage);
            }

            double? oldGrade = current.Grade;
            string? oldAbsence = current.Absence;
            ApplyUpdate(current, record);
            if (record.ExpectedUpdatedAt is { } expectedStamp)
            {
                // Re-arm the token with the caller's opened revision (not the
                // just-loaded row) so a commit landing between the load above
                // and this flush also conflicts at the database.
                context.Entry(current).Property(g => g.UpdatedAt).OriginalValue =
                    TruncateToMilliseconds(expectedStamp);
            }
            writes.Add(new Write(current, GradeImportChangeActions.Update, oldGrade, oldAbsence));
        }

        try
        {
            await context.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            // The updated_at token stopped matching between the load above and
            // this flush: another session committed first. Never overwrite it.
            throw Conflict(ModifiedInAnotherSessionMessage, ex);
        }
        catch (DbUpdateException ex) when (
            DbFailureClassifier.ClassifyChain(ex) == DbFailure.ConcurrentChange
            && staged.Values.Any(HasExpectation))
        {
            throw Conflict(ModifiedInAnotherSessionMessage, ex);
        }
        catch (DbUpdateException ex) when (allowRetry && DbFailureClassifier.ClassifyChain(ex) == DbFailure.Duplicate)
        {
            if (staged.Values.Any(HasExpectation))
            {
                // A sheet caller that expected its opened cell state must see
                // the conflict, not the legacy reload-and-overwrite retry.
                string message = staged.Values.Any(record => record.ExpectAbsent)
                    ? CreatedInAnotherSessionMessage
                    : ModifiedInAnotherSessionMessage;
                throw Conflict(message, ex);
            }
            foreach (EntityEntry<GradeRecord> tracked in context.ChangeTracker.Entries<GradeRecord>()
                .Where(e => e.State is EntityState.Added or EntityState.Modified)
                .ToList())
            {
                if (tracked.State == EntityState.Added)
                {
                    tracked.State = EntityState.Detached;
                }
                else
                {
                    tracked.CurrentValues.SetValues(tracked.OriginalValues);
                    tracked.State = EntityState.Unchanged;
                }
            }

            foreach (GradeRecord record in records)
            {
                if (record.Id < 0)
                {
                    record.Id = 0;
                }
            }

            return await SaveCoreWithRetryAsync(records, allowRetry: false, ct).ConfigureAwait(false);
        }

        return [.. writes.Select(write => new GradeWriteResult(
            write.Row.Id,
            write.Action,
            write.OldGrade,
            write.OldAbsence,
            write.Row.Grade,
            write.Row.Absence,
            write.Row.UpdatedAt))];
    }

    // DB-03: recoverable optimistic-concurrency conflict for sheet saves. The
    // code matches the project-wide CONCURRENT_CHANGE contract (Arabic message,
    // localized Errors.CONCURRENT_CHANGE in WPF, BusinessRule mapping on the
    // server); the first committed value always remains.
    private const string ConcurrentChangeCode = "CONCURRENT_CHANGE";
    private const string ModifiedInAnotherSessionMessage =
        "تم تعديل سجل النقطة في جلسة أخرى؛ يرجى إعادة التحميل.";
    private const string CreatedInAnotherSessionMessage =
        "تم إنشاء سجل النقطة في جلسة أخرى؛ يرجى إعادة التحميل.";
    private const string DeletedInAnotherSessionMessage =
        "تم حذف سجل النقطة في جلسة أخرى؛ يرجى إعادة التحميل.";

    private static BusinessRuleException Conflict(string message, Exception? innerException = null) =>
        new(message, ConcurrentChangeCode, innerException);

    private static bool HasExpectation(GradeRecord record) =>
        record.ExpectAbsent || record.ExpectedUpdatedAt.HasValue;

    /// <summary>Revisions are millisecond TEXT stamps (ADR-0003); compare at that precision.</summary>
    private static DateTime TruncateToMilliseconds(DateTime value) =>
        new(value.Ticks - (value.Ticks % TimeSpan.TicksPerMillisecond), value.Kind);

    private static void ApplyUpdate(GradeRecord current, GradeRecord record)
    {
        // Legacy upsert guard: WHERE grades.cycle_code = excluded.cycle_code. It is
        // now a hard failure (design §6.4): silently skipping a drifted row would
        // make the validator's diff and the write disagree.
        if (!string.Equals(current.CycleCode, record.CycleCode, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Stored grade {current.Id} belongs to cycle '{current.CycleCode}', not '{record.CycleCode}'.");
        }

        current.StudentId = record.StudentId;
        current.Grade = record.Grade;
        if (record.HasCellValue || record.Grade.HasValue || record.Absence is not null)
        {
            current.Absence = record.Absence;
        }

        // R7.6: never clear a manager-resolved teacher identity when the import
        // supplies no teacher or the same teacher under another spelling.
        bool keepResolvedTeacher = current.TeacherResolution == "resolved"
            && current.TeacherId is > 0
            && (string.IsNullOrWhiteSpace(record.TeacherName)
                || string.Equals(
                    LookupNormalizer.Normalize(record.TeacherName),
                    LookupNormalizer.Normalize(current.TeacherName),
                    StringComparison.Ordinal));
        if (!keepResolvedTeacher)
        {
            current.TeacherId = record.TeacherId;
            current.TeacherName = record.TeacherName;
        }

        // F4: a blank imported section must never blank the stored value.
        if (!string.IsNullOrWhiteSpace(record.Section))
        {
            current.Section = record.Section;
        }

        // New-key writes normalize the row's key/subject in place (legacy-row
        // adoption), so current consumers keep reading the suffixed subject.
        if (record.SubjectCode is not null && record.Assessment is not null)
        {
            current.SubjectCode = record.SubjectCode;
            current.Assessment = record.Assessment;
            current.Subject = record.Subject;
        }

        // Provenance is only copied when the incoming cell carries it, so a plain
        // grade edit never wipes an earlier import's source.
        if (record.MassarStudentId is not null)
        {
            current.MassarStudentId = record.MassarStudentId;
        }

        if (!string.IsNullOrWhiteSpace(record.SourceFileName))
        {
            current.SourceFileName = record.SourceFileName;
        }

        if (!string.IsNullOrWhiteSpace(record.SourceSha256))
        {
            current.SourceSha256 = record.SourceSha256;
        }

        if (record.ImportBatchId is not null)
        {
            current.ImportBatchId = record.ImportBatchId;
        }
    }

    /// <summary>
    /// Resolves each stored row to the key the backfill would give it, including
    /// the sole-row <c>EXAM_1</c> inference for an unsuffixed legacy subject.
    /// </summary>
    private static List<ResolvedRow> ResolveRows(List<GradeRecord> rows)
    {
        List<ResolvedRow> resolved = new(rows.Count);
        foreach (GradeRecord row in rows)
        {
            string? code = string.IsNullOrWhiteSpace(row.SubjectCode)
                ? MassarSubjectAliases.ResolveCode(SubjectAveraging.BaseSubject(row.Subject))
                : row.SubjectCode.Trim();
            string? assessment = string.IsNullOrWhiteSpace(row.Assessment)
                ? LegacyAssessmentSuffix.Parse(row.Subject)
                : row.Assessment.Trim();
            resolved.Add(new ResolvedRow(row, code, assessment));
        }

        Dictionary<(string SchoolYear, string StudentCode, string? Semester, string SubjectCode), int> subjectRows = [];
        foreach (ResolvedRow row in resolved.Where(row => row.Code is not null))
        {
            var key = (row.Row.SchoolYear, row.Row.StudentCode, row.Row.Semester, row.Code!);
            subjectRows[key] = subjectRows.GetValueOrDefault(key) + 1;
        }

        foreach (ResolvedRow row in resolved)
        {
            if (row.Code is not null && row.Assessment is null)
            {
                var key = (row.Row.SchoolYear, row.Row.StudentCode, row.Row.Semester, row.Code);
                if (subjectRows.GetValueOrDefault(key) == 1)
                {
                    row.Assessment = "EXAM_1";
                }
            }
        }

        return resolved;
    }

    private static IQueryable<GradeRecord> Base(Pencil2DbContext context, string? schoolYear, string? cycleCode) =>
        context.Set<GradeRecord>()
            .AsNoTracking()
            .Where(g => g.SchoolYear == schoolYear && g.CycleCode == cycleCode);

    private sealed record OwnerRow(int Id, string Code, string SchoolYear, string CycleCode, DateTime? ArchivedAt);

    private sealed class ResolvedRow(GradeRecord row, string? code, string? assessment)
    {
        public GradeRecord Row { get; } = row;

        public string? Code { get; } = code;

        public string? Assessment { get; set; } = assessment;
    }

    private sealed record Write(
        GradeRecord Row, string Action, double? OldGrade, string? OldAbsence);

    /// <summary>
    /// New key when both cell columns are set, otherwise the legacy key
    /// (student_code, subject, semester, school_year). Semester is compared as
    /// text (CAST(g.semester AS TEXT)), as the legacy upsert did.
    /// </summary>
    private readonly record struct StageKey(
        bool UsesNewKey,
        string SchoolYear,
        string StudentCode,
        string? Subject,
        string? SubjectCode,
        string? Assessment,
        string? Semester)
    {
        public static StageKey For(GradeRecord record) =>
            !string.IsNullOrWhiteSpace(record.SubjectCode) && !string.IsNullOrWhiteSpace(record.Assessment)
                ? Cell(record.SchoolYear, record.StudentCode, record.SubjectCode, record.Assessment, record.Semester)
                : Legacy(record);

        public static StageKey Cell(
            string schoolYear, string studentCode, string subjectCode, string assessment, string? semester) =>
            new(true, schoolYear, studentCode, null, subjectCode, assessment, semester);

        public static StageKey Legacy(GradeRecord record) =>
            new(false, record.SchoolYear, record.StudentCode, record.Subject, null, null, record.Semester);
    }
}
