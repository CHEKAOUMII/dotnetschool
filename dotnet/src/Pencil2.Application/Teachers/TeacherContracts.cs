using Pencil2.Domain.Teachers;

namespace Pencil2.Application.Teachers;

public sealed record TeacherListItem(
    int Id,
    string FullName,
    string? Ppr,
    string? Subject,
    TeacherScopeType Scope,
    bool NeedsReview,
    string? FullNameFr = null,
    string? Cin = null,
    string? Phone = null,
    string? Gender = null,
    string? Cadre = null,
    string? Grade = null,
    int? Echelon = null,
    string? FunctionTitle = null,
    string? Position = null,
    string? Statut = null,
    string? SpecialtySubject = null,
    string? Source = null,
    bool SurplusFlag = false,
    bool IsAssigned = false)
{
    /// <summary>Specialty wins over subject (legacy precomputed `_subjectLabel`).</summary>
    public string? SubjectLabel => TeacherListPredicates.SubjectLabel(SpecialtySubject, Subject);

    public string SourceLabel => TeacherListPredicates.SourceLabel(Source);

    public bool IsSurplus => TeacherListPredicates.IsSurplus(this);

    public bool IsTeachingRole => TeacherListPredicates.IsTeachingRole(FunctionTitle);

    public TeacherGenderKind GenderKind => TeacherListPredicates.ClassifyGender(Gender);

    public bool IsInstitutionWide => Scope == TeacherScopeType.InstitutionWide;
}

public enum TeacherGenderKind
{
    Unknown,
    Male,
    Female
}

public sealed record TeacherUpsert(
    string FullName,
    string SchoolYear,
    string? Ppr,
    string? Subject,
    string? FunctionCode,
    string? Phone,
    string? Email);

public sealed record TeacherFailure(string Code, string Message, long? MatchId = null)
{
    public static TeacherFailure DuplicatePpr { get; } =
        new("DUPLICATE_PPR", "رقم التأجير مسجل مسبقاً لأستاذ آخر في هذه السنة الدراسية.");
}

public sealed record TeacherSaveResult(
    int TeacherId,
    DateTime UpdatedAt,
    TeacherUpsert NormalizedFields,
    TeacherFailure? Failure)
{
    public static TeacherSaveResult Fail(TeacherFailure failure, TeacherUpsert fields) =>
        new(0, default, fields, failure);
}

public sealed record TeacherEditorContext(Teacher? Teacher, IReadOnlyList<Teacher> YearRoster);

public interface ITeacherRepository
{
    bool IsRemote => false;
    IReadOnlyList<Teacher> List(string schoolYear, CancellationToken ct = default);
    IReadOnlyList<Teacher> ListActiveForCycle(string schoolYear, string cycleCode, CancellationToken ct = default);
    Teacher? Find(int id, CancellationToken ct = default);
    int Add(Teacher teacher, CancellationToken ct = default);
    void Update(Teacher teacher, CancellationToken ct = default);
    void Update(Teacher teacher, DateTime? expectedUpdatedAt, CancellationToken ct = default);
    void SoftDelete(int id, CancellationToken ct = default);
    int SoftDeleteByYear(string schoolYear, CancellationToken ct = default);
}

/// <summary>
/// Staff-list filter state. Exact-match filters use the raw stored value; empty
/// means "all". Option values mirror the legacy select values.
/// </summary>
public sealed record TeacherQuery(
    string Text = "",
    string Gender = "",
    string Subject = "",
    string Cadre = "",
    string Source = "",
    string Function = "",
    bool SurplusOnly = false)
{
    public const string GenderMale = "ذكور";
    public const string GenderFemale = "إناث";
    public const string FunctionTeaching = "تدريس";
    public const string FunctionNonTeaching = "غير تدريس";
    public const string SourceMinistryFile = "agent_xml";
    public const string SourceFet = "fet";
    public const string SourceManual = "manual";

    /// <summary>Legacy page size; no sorting in the legacy page.</summary>
    public const int DefaultPageSize = 20;
}

/// <summary>Header stat cards, computed over the unfiltered scoped set.</summary>
public sealed record TeacherStats(
    int Total,
    int FromMinistryFile,
    int Male,
    int Female,
    int Surplus);
