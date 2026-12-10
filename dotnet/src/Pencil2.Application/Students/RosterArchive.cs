using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Domain.Common;
using Pencil2.Domain.Students;

namespace Pencil2.Application.Students;

/// <summary>Stable codes for archive refusal, identity conflicts, and schema wait.</summary>
public static class RosterArchiveCodes
{
    public const string IdentityConflict = "ARCHIVED_IDENTITY";
    public const string ConcurrentChange = "CONCURRENT_CHANGE";
    public const string SchemaPending = "ARCHIVE_SCHEMA_PENDING";
    public const string LetterSchemaPending = "LETTER_EDITION_SCHEMA_PENDING";
    public const string LetterConflict = "LETTER_AUTHORITY_CONFLICT";
    public const string LetterUnresolved = "LETTER_AUTHORITY_UNRESOLVED";
}

public enum RosterSubject
{
    Student,
    Teacher,
}

/// <summary>Current hides archived rows. Archived returns only archived rows. Both exclude soft-deleted rows.</summary>
public enum RosterListScope
{
    Current,
    Archived,
}

public enum RosterArchiveStatus
{
    Archived,
    AlreadyArchived,
    NotFound,
    Conflict,
    Unavailable,
}

/// <summary>One student or teacher row for the current roster or the archived filter.</summary>
public sealed record RosterArchiveCandidate(
    long Id,
    RosterSubject Subject,
    string DisplayName,
    string? Identifier,
    string SchoolYear,
    string CycleCode,
    DateTime? ArchivedAt,
    bool Active)
{
    public bool IsArchived => ArchivedAt.HasValue;
}

public sealed record RosterArchiveRequest(
    long Id,
    string SchoolYear,
    string CycleCode,
    DateTime? ExpectedUpdatedAt);

public sealed record RosterArchiveResult(
    RosterArchiveStatus Status,
    long Id,
    DateTime? ArchivedAt,
    DateTime? UpdatedAt)
{
    public string? Code => Status switch
    {
        RosterArchiveStatus.Conflict => RosterArchiveCodes.ConcurrentChange,
        RosterArchiveStatus.Unavailable => RosterArchiveCodes.SchemaPending,
        _ => null,
    };

    public string Message => Status switch
    {
        RosterArchiveStatus.Archived => "أُرشف السجل. يبقى تاريخه في سنة بياناته.",
        RosterArchiveStatus.AlreadyArchived => "السجل مؤرشف مسبقاً.",
        RosterArchiveStatus.NotFound => "تعذر العثور على السجل في السنة والسلك المحددين.",
        RosterArchiveStatus.Conflict => "تم تعديل السجل في جلسة أخرى. أعد تحميله قبل الأرشفة.",
        _ => "حقول تاريخ الأرشفة غير جاهزة بعد.",
    };
}

public sealed record RosterArchivePage(bool ArchiveColumnReady, IReadOnlyList<RosterArchiveCandidate> Rows);

/// <summary>
/// Persistence for an archive stamp that is independent of soft delete.
/// Column names expected from the schema owner: students.archived_at and teachers.archived_at,
/// UTC text <c>yyyy-MM-ddTHH:mm:ss.fffZ</c>. Until those columns exist, writes report
/// <see cref="RosterArchiveStatus.Unavailable"/> and current lists stay unchanged.
/// </summary>
public interface IRosterArchiveStore
{
    Task<RosterArchivePage> ListStudentsAsync(
        string schoolYear, string cycleCode, RosterListScope scope, CancellationToken ct);

    Task<RosterArchivePage> ListTeachersAsync(
        string schoolYear, string cycleCode, RosterListScope scope, CancellationToken ct);

    Task<RosterArchiveCandidate?> FindStudentByCodeAsync(
        string code, string schoolYear, string cycleCode, CancellationToken ct);

    Task<RosterArchiveResult> ArchiveStudentAsync(
        RosterArchiveRequest request, DateTime archivedAt, long? actorUserId, CancellationToken ct);

    Task<RosterArchiveResult> ArchiveTeacherAsync(
        RosterArchiveRequest request, DateTime archivedAt, long? actorUserId, CancellationToken ct);
}

/// <summary>
/// Shown when a current write or import meets a code or hire number that an archived row still holds.
/// </summary>
public sealed class RosterArchiveException : BusinessRuleException
{
    public RosterArchiveException(string message, long matchId, DateTime? archivedAt)
        : base(message, RosterArchiveCodes.IdentityConflict)
    {
        MatchId = matchId;
        ArchivedAt = archivedAt;
    }

    public long MatchId { get; }

    public DateTime? ArchivedAt { get; }

    public static RosterArchiveException ForStudent(long id, string? code, DateTime archivedAt) =>
        new($"رمز التلميذ {Show(code, id)} محجوز لسجل مؤرشف ({id.ToString(System.Globalization.CultureInfo.InvariantCulture)}). افتح السجل للتحقق من الهوية.",
            id, archivedAt);

    public static RosterArchiveException ForTeacher(long id, string? ppr, DateTime archivedAt) =>
        new($"رقم التأجير {Show(ppr, id)} محجوز لسجل مؤرشف ({id.ToString(System.Globalization.CultureInfo.InvariantCulture)}). افتح السجل للتحقق من الهوية.",
            id, archivedAt);

    private static string Show(string? identifier, long id) =>
        string.IsNullOrWhiteSpace(identifier) ? id.ToString(System.Globalization.CultureInfo.InvariantCulture) : identifier.Trim();
}

/// <summary>
/// Archives a student or teacher inside the data year and selected cycle.
/// Does not soft-delete the row, clear the year, or touch grades, absences, movements, letters, or assignments.
/// An archived teacher stays <c>Active</c> as stored and is still ineligible for current assignment.
/// </summary>
public sealed class RosterArchiveService(
    IRosterArchiveStore store,
    IUnitOfWork unit,
    IActorProvider actor,
    IAcademicWriteGuard guard,
    TimeProvider clock)
{
    public Task<RosterArchivePage> ListStudentsAsync(
        string schoolYear, string cycleCode, RosterListScope scope, CancellationToken ct = default)
    {
        var (year, cycle) = RequireScope(schoolYear, cycleCode);
        return store.ListStudentsAsync(year, cycle, scope, ct);
    }

    public Task<RosterArchivePage> ListTeachersAsync(
        string schoolYear, string cycleCode, RosterListScope scope, CancellationToken ct = default)
    {
        var (year, cycle) = RequireScope(schoolYear, cycleCode);
        return store.ListTeachersAsync(year, cycle, scope, ct);
    }

    public Task<RosterArchiveCandidate?> FindStudentByCodeAsync(
        string code, string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        var (year, cycle) = RequireScope(schoolYear, cycleCode);
        return store.FindStudentByCodeAsync(code.Trim(), year, cycle, ct);
    }

    public Task<RosterArchiveResult> ArchiveStudentAsync(RosterArchiveRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (year, cycle) = RequireScope(request.SchoolYear, request.CycleCode);
        guard.Require(AcademicWriteIntent.ForYear(Capability.StudentsWrite, year));
        return ArchiveAsync(request with { SchoolYear = year, CycleCode = cycle }, student: true, ct);
    }

    public Task<RosterArchiveResult> ArchiveTeacherAsync(RosterArchiveRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (year, cycle) = RequireScope(request.SchoolYear, request.CycleCode);
        guard.Require(AcademicWriteIntent.ForYear(Capability.TeachersWrite, year));
        return ArchiveAsync(request with { SchoolYear = year, CycleCode = cycle }, student: false, ct);
    }

    private Task<RosterArchiveResult> ArchiveAsync(RosterArchiveRequest request, bool student, CancellationToken ct)
    {
        DateTime archivedAt = clock.GetUtcNow().UtcDateTime;
        long actorId = actor.Current.UserId;
        return unit.ExecuteImmediateAsync(
            token => student
                ? store.ArchiveStudentAsync(request, archivedAt, actorId, token)
                : store.ArchiveTeacherAsync(request, archivedAt, actorId, token),
            ct);
    }

    private static (string Year, string Cycle) RequireScope(string schoolYear, string cycleCode)
    {
        string year = StudentValidation.RequireSchoolYear(schoolYear);
        if (string.IsNullOrWhiteSpace(cycleCode))
        {
            throw new StudentValidationException("السلك التعليمي مطلوب لأرشفة السجل.");
        }

        return (year, cycleCode.Trim());
    }
}
