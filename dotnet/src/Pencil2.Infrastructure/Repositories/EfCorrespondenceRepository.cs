using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Absences;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

/// <summary>
/// EF implementation of <see cref="ICorrespondenceRepository"/>. Each operation
/// leases a context from the ambient scope: a short-lived context of its own, or
/// the unit-of-work context when one is active. Soft-deleted rows are excluded
/// by the global filter. There is no database FK to students (the legacy
/// <c>student_id</c> is long while <c>Student.Id</c> is int), so
/// <see cref="InsertAsync"/> resolves the owner (code first, id fallback) and
/// stamps the authoritative id, code and cycle onto every letter it writes.
/// </summary>
public sealed class EfCorrespondenceRepository : ICorrespondenceRepository
{
    private readonly AmbientDbScope _db;

    public EfCorrespondenceRepository(
        IDbContextFactory<Pencil2DbContext> factory, AmbientDbScope? ambient = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _db = ambient ?? new AmbientDbScope(factory);
    }

    public async Task<IReadOnlyList<CorrespondenceLetterDto>> ListByYearAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        List<CorrespondenceLetter> rows = await context.CorrespondenceLetters
            .AsNoTracking()
            .Where(l => l.SchoolYear == schoolYear && l.CycleCode == cycleCode)
            .OrderBy(l => l.StudentCode).ThenBy(l => l.LetterDate)
            .ToListAsync(ct).ConfigureAwait(false);
        StudentMaps maps = await LoadMapsAsync(context, rows, cycleCode, ct).ConfigureAwait(false);
        return rows.Select(l => ToDto(l, maps)).ToList();
    }

    public async Task<IReadOnlyList<CorrespondenceLetterDto>> ListByStudentAsync(
        long studentId, string cycleCode, CancellationToken ct = default)
    {
        if (studentId <= 0)
        {
            return [];
        }

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        List<CorrespondenceLetter> rows = await context.CorrespondenceLetters
            .AsNoTracking()
            .Where(l => l.StudentId == studentId && l.CycleCode == cycleCode)
            .OrderBy(l => l.LetterDate)
            .ToListAsync(ct).ConfigureAwait(false);
        StudentMaps maps = await LoadMapsAsync(context, rows, cycleCode, ct).ConfigureAwait(false);
        return rows.Select(l => ToDto(l, maps)).ToList();
    }

    public async Task<IReadOnlyList<CorrespondenceRecordYear>> ListRecordYearsByIdsAsync(
        IReadOnlyCollection<long> letterIds, string cycleCode, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(letterIds);
        long[] ids = letterIds.Where(id => id > 0).Distinct().ToArray();
        if (ids.Length == 0)
        {
            return [];
        }

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        List<CorrespondenceRecordYear> years = new(ids.Length);
        foreach (long[] chunk in ids.Chunk(500))
        {
            years.AddRange(await context.CorrespondenceLetters
                .AsNoTracking()
                .Where(letter => chunk.Contains(letter.Id) && letter.CycleCode == cycleCode)
                .Select(letter => new CorrespondenceRecordYear(letter.Id, letter.SchoolYear))
                .ToListAsync(ct)
                .ConfigureAwait(false));
        }

        return years;
    }

    public async Task<long> InsertAsync(
        Domain.Absences.CorrespondenceLetter letter, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(letter);
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        Student owner = await ResolveOwnerAsync(context, letter, ct).ConfigureAwait(false);
        letter.StudentId = owner.Id;
        letter.StudentCode = owner.Code;
        letter.CycleCode = owner.CycleCode;
        context.CorrespondenceLetters.Add(letter);
        await context.SaveChangesAsync(ct).ConfigureAwait(false);
        return letter.Id;
    }

    public async Task MarkPrintedAsync(
        long id, string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        if (id <= 0)
        {
            return;
        }

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        CorrespondenceLetter? letter = await context.CorrespondenceLetters
            .FirstOrDefaultAsync(
                l => l.Id == id && l.SchoolYear == schoolYear && l.CycleCode == cycleCode,
                ct)
            .ConfigureAwait(false);
        if (letter != null)
        {
            letter.Printed = true;
            await context.SaveChangesAsync(ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Strict owner lookup for a single-row write: student_code first, student_id
    /// fallback. Unknown or foreign-cycle owners throw; the long id fallback only
    /// resolves inside the int student-key range.
    /// </summary>
    private static async Task<Student> ResolveOwnerAsync(
        Pencil2DbContext context, CorrespondenceLetter letter, CancellationToken ct)
    {
        string code = (letter.StudentCode ?? string.Empty).Trim();
        if (code.Length > 0)
        {
            Student? byCode = await context.Students.FirstOrDefaultAsync(
                s => s.Code == code && s.SchoolYear == letter.SchoolYear, ct).ConfigureAwait(false);
            if (byCode == null)
            {
                throw new AbsenceValidationException(
                    $"لا يوجد تلميذ بالرمز {code} في السنة الدراسية المحددة");
            }

            if (!string.Equals(byCode.CycleCode, letter.CycleCode, StringComparison.Ordinal))
            {
                throw new AbsenceValidationException(
                    $"التلميذ بالرمز {code} لا ينتمي إلى السلك التعليمي النشط");
            }

            return byCode;
        }

        long id = letter.StudentId ?? 0;
        Student? byId = id > 0 && id <= int.MaxValue
            ? await context.Students.FirstOrDefaultAsync(
                s => s.Id == (int)id && s.SchoolYear == letter.SchoolYear, ct).ConfigureAwait(false)
            : null;
        if (byId == null)
        {
            throw new AbsenceValidationException(
                $"لا يوجد تلميذ بالرقم {letter.StudentId} في السنة الدراسية المحددة");
        }

        if (!string.Equals(byId.CycleCode, letter.CycleCode, StringComparison.Ordinal))
        {
            throw new AbsenceValidationException(
                $"التلميذ بالرقم {letter.StudentId} لا ينتمي إلى السلك التعليمي النشط");
        }

        return byId;
    }

    private static async Task<StudentMaps> LoadMapsAsync(
        Pencil2DbContext context, List<CorrespondenceLetter> rows, string cycleCode, CancellationToken ct)
    {
        List<string> codes = rows
            .Select(l => l.StudentCode)
            .Where(c => c != null)
            .Distinct(StringComparer.Ordinal)
            .ToList()!;
        List<Student> students = await context.Students
            .AsNoTracking()
            .Where(s => s.CycleCode == cycleCode && codes.Contains(s.Code))
            .ToListAsync(ct).ConfigureAwait(false);
        return new StudentMaps(
            students.ToDictionary(s => s.Id),
            students
                .GroupBy(s => new CodeYear(s.Code, s.SchoolYear))
                .ToDictionary(g => g.Key, g => g.First()));
    }

    private static CorrespondenceLetterDto ToDto(CorrespondenceLetter letter, StudentMaps maps)
    {
        Student? s = OwnerOf(letter, maps);
        return new CorrespondenceLetterDto(
            letter.Id, letter.StudentId, letter.StudentCode, s?.FullName, s?.Section,
            letter.LetterType, letter.LetterDate, letter.TotalHours,
            letter.SchoolYear, letter.CycleCode ?? string.Empty, letter.Printed);
    }

    /// <summary>
    /// Joins the display owner id-first with a (code, school_year) fallback. The
    /// long <c>StudentId</c> is only dereferenced inside the int student-key range.
    /// </summary>
    private static Student? OwnerOf(CorrespondenceLetter letter, StudentMaps maps)
    {
        if (letter.StudentId.HasValue && letter.StudentId.Value > 0 &&
            letter.StudentId.Value <= int.MaxValue &&
            maps.ById.TryGetValue((int)letter.StudentId.Value, out Student? byId))
        {
            return byId;
        }

        if (letter.StudentCode != null &&
            maps.ByCodeYear.TryGetValue(new CodeYear(letter.StudentCode, letter.SchoolYear), out Student? byCode))
        {
            return byCode;
        }

        return null;
    }

    private sealed record CodeYear(string Code, string SchoolYear);

    private sealed record StudentMaps(
        Dictionary<int, Student> ById, Dictionary<CodeYear, Student> ByCodeYear);
}
