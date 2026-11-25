// Teacher personal-form data contracts + use cases. The repository port keeps EF
// out of the application; the service applies validation, capability and
// closed-year guards, and keeps blank (null) distinct from recorded false/zero.
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Domain.Common;
using Pencil2.Domain.Teachers;

namespace Pencil2.Application.Teachers;

/// <summary>One further qualification row as entered in the teacher window.</summary>
public sealed record TeacherQualificationEntry(
    string Kind, string? Title, string? Specialty, string? AwardingInstitution, string? Year);

/// <summary>One service-history row as entered in the teacher window.</summary>
public sealed record TeacherServiceEntry(
    string? Task, string? Institution, string? Locality, string? Directorate, string? FromDate, string? ToDate);

/// <summary>All additional personal-form fields for one teacher and data school year.</summary>
public sealed record TeacherProfileDetailsData
{
    public string? Nationality { get; init; }
    public string? SalaryScale { get; init; }
    public string? InstitutionAppointmentDate { get; init; }
    public string? LastAcademicQualificationType { get; init; }
    public string? LastAcademicQualificationTitle { get; init; }
    public string? LastAcademicQualificationSpecialty { get; init; }
    public string? LastAcademicQualificationInstitution { get; init; }
    public string? LastAcademicQualificationYear { get; init; }
    public string? LastProfessionalQualificationTitle { get; init; }
    public string? LastProfessionalQualificationSpecialty { get; init; }
    public string? LastProfessionalQualificationInstitution { get; init; }
    public string? LastProfessionalQualificationYear { get; init; }
    public double? InspectionScore { get; init; }
    public string? InspectionYear { get; init; }
    public double? AdministrativeScore { get; init; }
    public int? ChildrenCount { get; init; }
    public bool? SpouseWorksInMinistry { get; init; }
    public string? SpousePpr { get; init; }
    public double? WeeklySupportHours { get; init; }
    public double? WeeklyActivityHours { get; init; }
    public string? SupportNote { get; init; }
    public string? ActivityNote { get; init; }
    public int? ReferenceWeeklyHours { get; init; }
    public string? Notes { get; init; }

    public static TeacherProfileDetailsData Empty { get; } = new();
}
/// <summary>Stored additional profile data, including ordered child rows.</summary>
public sealed record TeacherProfileDetailsSnapshot(
    int TeacherId,
    string SchoolYear,
    TeacherProfileDetailsData Data,
    IReadOnlyList<TeacherQualificationEntry> Qualifications,
    IReadOnlyList<TeacherServiceEntry> ServiceHistory,
    DateTime? UpdatedAt);

/// <summary>Complete save request for the annual profile aggregate.</summary>
public sealed record TeacherProfileSaveRequest(
    int TeacherId,
    string SchoolYear,
    TeacherProfileDetailsData Data,
    IReadOnlyList<TeacherQualificationEntry> Qualifications,
    IReadOnlyList<TeacherServiceEntry> ServiceHistory,
    DateTime? ExpectedUpdatedAt = null,
    bool ExpectAbsent = false);

/// <summary>Save outcome: the stored snapshot, or an Arabic user-facing error.</summary>
public sealed record TeacherProfileSaveResult(TeacherProfileDetailsSnapshot? Snapshot, string? ErrorCode, string? ErrorMessage)
{
    public bool Succeeded => Snapshot is not null && ErrorMessage is null;
}

/// <summary>Persistence port for the teacher annual profile aggregate.</summary>
public interface ITeacherProfileDetailsRepository
{
    Task<TeacherProfileDetailsSnapshot?> GetAsync(int teacherId, string schoolYear, CancellationToken ct = default);

    Task<TeacherProfileDetailsSnapshot> SaveAsync(
        TeacherProfileSaveRequest request, CancellationToken ct = default);
}
/// <summary>
/// Loads and saves the annual additional profile data. The teacher row remains the
/// source of core fields; this service only owns the personal-form supplement.
/// </summary>
public sealed class TeacherProfileService
{
    private readonly ITeacherRepository _teachers;
    private readonly ITeacherProfileDetailsRepository _repository;
    private readonly IAcademicWriteGuard _guard;
    private readonly IUnitOfWork? _unit;
    private readonly TimeProvider _clock;
    private const int PprMaxLength = 32;

    public TeacherProfileService(
        ITeacherRepository teachers,
        ITeacherProfileDetailsRepository repository,
        IActorProvider actor,
        IAcademicWriteGuard? guard = null,
        IUnitOfWork? unit = null,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(teachers);
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(actor);
        _teachers = teachers;
        _repository = repository;
        _unit = unit;
        _clock = clock ?? TimeProvider.System;
        _guard = guard ?? new AcademicWriteGuard(
            actor, PermissiveSchoolYearCalendarSnapshot.Instance, _clock);
    }

    /// <summary>True when the year accepts teacher writes for the signed-in actor.</summary>
    [ReadOnlyOperation]
    public bool IsWritable(string? schoolYear)
    {
        if (string.IsNullOrWhiteSpace(schoolYear))
        {
            return false;
        }

        try
        {
            return _guard.Evaluate(AcademicWriteIntent.ForYear(Capability.TeachersWrite, schoolYear.Trim())).IsAllowed;
        }
        catch (Exception ex) when (ex is AuthorizationException or BusinessRuleException)
        {
            return false;
        }
    }

    public Task<TeacherProfileDetailsSnapshot?> LoadAsync(
        int teacherId, string schoolYear, CancellationToken ct = default)
    {
        if (teacherId <= 0 || string.IsNullOrWhiteSpace(schoolYear))
        {
            return Task.FromResult<TeacherProfileDetailsSnapshot?>(null);
        }

        Teacher? teacher = _teachers.Find(teacherId, ct);
        if (teacher is null || teacher.DeletedAt is not null
            || !string.Equals(teacher.SchoolYear, schoolYear.Trim(), StringComparison.Ordinal))
        {
            return Task.FromResult<TeacherProfileDetailsSnapshot?>(null);
        }

        return _repository.GetAsync(teacherId, schoolYear.Trim(), ct);
    }
    public async Task<TeacherProfileSaveResult> SaveAsync(
        TeacherProfileSaveRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Data);
        string year = request.SchoolYear?.Trim() ?? string.Empty;
        if (request.TeacherId <= 0 || year.Length == 0)
        {
            return new(null, "INVALID_RECORD", "معرف الأستاذ والسنة الدراسية مطلوبان");
        }

        Teacher? teacher = _teachers.Find(request.TeacherId, ct);
        if (teacher is null || teacher.DeletedAt is not null)
        {
            return new(null, AffiliationErrors.TeacherNotFound, "الأستاذ غير موجود");
        }

        if (!string.Equals(teacher.SchoolYear, year, StringComparison.Ordinal))
        {
            return new(null, AffiliationErrors.SchoolYearMismatch, "السنة الدراسية لا تطابق سنة الأستاذ");
        }

        TeacherProfileSaveRequest normalized = Normalize(request);
        string? validation = Validate(normalized);
        if (validation is not null)
        {
            return new(null, "INVALID_RECORD", validation);
        }

        try
        {
            _guard.Require(AcademicWriteIntent.ForYear(Capability.TeachersWrite, year));
            TeacherProfileDetailsSnapshot saved = _unit is null
                ? await _repository.SaveAsync(normalized, ct).ConfigureAwait(false)
                : await _unit.ExecuteAsync(
                    token => _repository.SaveAsync(normalized, token), ct).ConfigureAwait(false);
            return new(saved, null, null);
        }
        catch (AuthorizationException ex)
        {
            return new(null, AuthorizationErrorCodes.Forbidden,
                string.IsNullOrWhiteSpace(ex.Message) ? "ليست لديك صلاحية لتعديل بيانات الأستاذ" : ex.Message);
        }
        catch (BusinessRuleException ex)
        {
            return new(null, ex.Code ?? "SAVE_REFUSED", ex.Message);
        }
    }
    internal static TeacherProfileSaveRequest Normalize(TeacherProfileSaveRequest request)
    {
        TeacherProfileDetailsData d = request.Data;
        TeacherProfileDetailsData clean = new()
        {
            Nationality = Blank(d.Nationality),
            SalaryScale = Blank(d.SalaryScale),
            InstitutionAppointmentDate = Blank(d.InstitutionAppointmentDate),
            LastAcademicQualificationType = Blank(d.LastAcademicQualificationType),
            LastAcademicQualificationTitle = Blank(d.LastAcademicQualificationTitle),
            LastAcademicQualificationSpecialty = Blank(d.LastAcademicQualificationSpecialty),
            LastAcademicQualificationInstitution = Blank(d.LastAcademicQualificationInstitution),
            LastAcademicQualificationYear = Blank(d.LastAcademicQualificationYear),
            LastProfessionalQualificationTitle = Blank(d.LastProfessionalQualificationTitle),
            LastProfessionalQualificationSpecialty = Blank(d.LastProfessionalQualificationSpecialty),
            LastProfessionalQualificationInstitution = Blank(d.LastProfessionalQualificationInstitution),
            LastProfessionalQualificationYear = Blank(d.LastProfessionalQualificationYear),
            InspectionScore = d.InspectionScore,
            InspectionYear = Blank(d.InspectionYear),
            AdministrativeScore = d.AdministrativeScore,
            ChildrenCount = d.ChildrenCount,
            SpouseWorksInMinistry = d.SpouseWorksInMinistry,
            SpousePpr = d.SpouseWorksInMinistry == true ? Blank(d.SpousePpr) : null,
            WeeklySupportHours = d.WeeklySupportHours,
            WeeklyActivityHours = d.WeeklyActivityHours,
            SupportNote = Blank(d.SupportNote),
            ActivityNote = Blank(d.ActivityNote),
            ReferenceWeeklyHours = d.ReferenceWeeklyHours,
            Notes = Blank(d.Notes),
        };
        List<TeacherQualificationEntry> qualifications = request.Qualifications
            .Where(IsNotBlank)
            .Select(q => new TeacherQualificationEntry(
                NormalizeKind(q.Kind), Blank(q.Title), Blank(q.Specialty),
                Blank(q.AwardingInstitution), Blank(q.Year)))
            .ToList();
        List<TeacherServiceEntry> services = request.ServiceHistory
            .Where(IsNotBlank)
            .Select(s => new TeacherServiceEntry(
                Blank(s.Task), Blank(s.Institution), Blank(s.Locality),
                Blank(s.Directorate), Blank(s.FromDate), Blank(s.ToDate)))
            .ToList();
        return request with { SchoolYear = request.SchoolYear.Trim(), Data = clean, Qualifications = qualifications, ServiceHistory = services };
    }
    internal static string? Validate(TeacherProfileSaveRequest request)
    {
        TeacherProfileDetailsData d = request.Data;
        if (d.WeeklySupportHours is { } support && (!double.IsFinite(support) || support < 0 || support > 60))
        {
            return "ساعات الدعم الأسبوعية يجب أن تكون بين 0 و60";
        }
        if (d.WeeklyActivityHours is { } activity && (!double.IsFinite(activity) || activity < 0 || activity > 60))
        {
            return "ساعات الأنشطة الأسبوعية يجب أن تكون بين 0 و60";
        }
        if (d.InspectionScore is { } inspection && (!double.IsFinite(inspection) || inspection < 0 || inspection > 20))
        {
            return "نقطة التفتيش يجب أن تكون بين 0 و20";
        }
        if (d.AdministrativeScore is { } administrative && (!double.IsFinite(administrative) || administrative < 0 || administrative > 20))
        {
            return "النقطة الإدارية يجب أن تكون بين 0 و20";
        }
        if (d.ChildrenCount is < 0 or > 40)
        {
            return "عدد الأطفال يجب أن يكون بين 0 و40";
        }
        if (d.ReferenceWeeklyHours is not null && !TeacherWorkloadReference.IsValid(d.ReferenceWeeklyHours))
        {
            return "النصاب المرجعي يجب أن يكون 24 (إعدادي) أو 21 (تأهيلي)";
        }
        if (d.SpousePpr is { Length: > PprMaxLength })
        {
            return "رقم تأجير الزوج/الزوجة طويل جدا";
        }
        return null;
    }
    private static string? Blank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string NormalizeKind(string? kind) =>
        string.Equals(kind?.Trim(), TeacherQualification.ProfessionalKind, StringComparison.OrdinalIgnoreCase)
            ? TeacherQualification.ProfessionalKind
            : TeacherQualification.AcademicKind;

    private static bool IsNotBlank(TeacherQualificationEntry q) =>
        !string.IsNullOrWhiteSpace(q.Title) || !string.IsNullOrWhiteSpace(q.Specialty)
        || !string.IsNullOrWhiteSpace(q.AwardingInstitution) || !string.IsNullOrWhiteSpace(q.Year);

    private static bool IsNotBlank(TeacherServiceEntry s) =>
        !string.IsNullOrWhiteSpace(s.Task) || !string.IsNullOrWhiteSpace(s.Institution)
        || !string.IsNullOrWhiteSpace(s.Locality) || !string.IsNullOrWhiteSpace(s.Directorate)
        || !string.IsNullOrWhiteSpace(s.FromDate) || !string.IsNullOrWhiteSpace(s.ToDate);
}
