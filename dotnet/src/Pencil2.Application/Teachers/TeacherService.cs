// M6 teacher CRUD use cases.
// Spec: main/ipc/staff.js channels teachers:getAll/getScoped/getAssignments,
// add/update/delete/deleteByYear/importBulk. Delete is admin-only in Electron;
// target policy: soft delete + audit for core records (P0.18).

using Pencil2.Domain.Teachers;

namespace Pencil2.Application.Teachers;

public sealed record TeacherListItem(
    int Id,
    string FullName,
    string? Ppr,
    string? Subject,
    TeacherScopeType Scope,
    bool NeedsReview);

public sealed record TeacherUpsert(
    string FullName,
    string SchoolYear,
    string? Ppr,
    string? Subject,
    string? FunctionCode,
    string? Phone,
    string? Email);

public sealed record TeacherFailure(string Code, string Message);

public interface ITeacherRepository
{
    IReadOnlyList<Teacher> List(string schoolYear, CancellationToken ct = default);
    Teacher? Find(int id, CancellationToken ct = default);
    int Add(Teacher teacher, CancellationToken ct = default);
    void Update(Teacher teacher, CancellationToken ct = default);
    void SoftDelete(int id, CancellationToken ct = default);
    int SoftDeleteByYear(string schoolYear, CancellationToken ct = default);
}

public sealed class TeacherService
{
    private readonly ITeacherRepository _repo;

    public TeacherService(ITeacherRepository repo) => _repo = repo;

    public IReadOnlyList<TeacherListItem> List(string schoolYear, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        return _repo.List(schoolYear, ct)
            .Where(t => t.DeletedAt is null)
            .Select(t =>
            {
                var scope = MinistryFunctionClassifier.Classify(t.FunctionCode);
                return new TeacherListItem(t.Id, t.FullName, t.Ppr, t.Subject,
                    scope.ScopeType, scope.NeedsReview);
            })
            .ToList();
    }

    /// <summary>Review queue: blank function codes that need manual scoping.</summary>
    public IReadOnlyList<TeacherListItem> ReviewQueue(string schoolYear, CancellationToken ct = default) =>
        List(schoolYear, ct).Where(t => t.NeedsReview).ToList();

    public TeacherFailure? Add(TeacherUpsert upsert, CancellationToken ct = default)
    {
        var failure = Validate(upsert);
        if (failure is not null)
        {
            return failure;
        }

        var now = DateTime.UtcNow;
        _repo.Add(new Teacher
        {
            SchoolYear = upsert.SchoolYear.Trim(),
            FullName = upsert.FullName.Trim(),
            Ppr = BlankToNull(upsert.Ppr),
            Subject = BlankToNull(upsert.Subject),
            FunctionCode = BlankToNull(upsert.FunctionCode),
            Phone = BlankToNull(upsert.Phone),
            Email = BlankToNull(upsert.Email),
            CreatedAt = now,
            UpdatedAt = now
        }, ct);
        return null;
    }

    public TeacherFailure? Update(int id, TeacherUpsert upsert, CancellationToken ct = default)
    {
        var failure = Validate(upsert);
        if (failure is not null)
        {
            return failure;
        }

        var existing = _repo.Find(id, ct);
        if (existing is null || existing.DeletedAt is not null)
        {
            return new TeacherFailure(AffiliationErrors.TeacherNotFound, "الأستاذ غير موجود");
        }

        if (!string.Equals(existing.SchoolYear, upsert.SchoolYear.Trim(), StringComparison.Ordinal))
        {
            return new TeacherFailure(AffiliationErrors.SchoolYearMismatch,
                "السنة الدراسية لا تطابق سنة الأستاذ");
        }

        existing.FullName = upsert.FullName.Trim();
        existing.Ppr = BlankToNull(upsert.Ppr);
        existing.Subject = BlankToNull(upsert.Subject);
        existing.FunctionCode = BlankToNull(upsert.FunctionCode);
        existing.Phone = BlankToNull(upsert.Phone);
        existing.Email = BlankToNull(upsert.Email);
        existing.UpdatedAt = DateTime.UtcNow;
        _repo.Update(existing, ct);
        return null;
    }

    public TeacherFailure? Delete(int id, CancellationToken ct = default)
    {
        var existing = _repo.Find(id, ct);
        if (existing is null || existing.DeletedAt is not null)
        {
            return new TeacherFailure(AffiliationErrors.TeacherNotFound, "الأستاذ غير موجود");
        }

        _repo.SoftDelete(id, ct);
        return null;
    }

    private static TeacherFailure? Validate(TeacherUpsert upsert)
    {
        if (string.IsNullOrWhiteSpace(upsert.FullName))
        {
            return new TeacherFailure("INVALID_RECORD", "اسم الأستاذ مطلوب");
        }

        if (string.IsNullOrWhiteSpace(upsert.SchoolYear))
        {
            return new TeacherFailure("INVALID_SCHOOL_YEAR", "الموسم الدراسي مطلوب");
        }

        return null;
    }

    private static string? BlankToNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
