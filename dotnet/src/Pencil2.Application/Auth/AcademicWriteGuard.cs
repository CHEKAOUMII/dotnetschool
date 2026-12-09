using Pencil2.Application.Calendar;
using Pencil2.Application.Absences;
using Pencil2.Application.Grades;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.Fet;
using Pencil2.Application.Profile;
using Pencil2.Application.Students;
using Pencil2.Application.StageRules;
using Pencil2.Application.StageRules.Packages;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;

namespace Pencil2.Application.Auth;

/// <summary>
/// Stable error codes returned or thrown by <see cref="AcademicWriteGuard"/> (D-SA11).
/// </summary>
public static class AcademicWriteGuardErrorCodes
{
    /// <summary>Academic year is closed for writes (D-SA1).</summary>
    public const string YearClosed = "YEAR_CLOSED";

    /// <summary>Academic year identifier is missing or blank.</summary>
    public const string InvalidSchoolYear = "INVALID_SCHOOL_YEAR";

    public const string NonCurrentYear = "NON_CURRENT_SCHOOL_YEAR";
    public const string DestinationSwitching = "DESTINATION_SWITCHING";

    /// <summary>Academic term is closed for writes (D-SA3, Task 11).</summary>
    public const string TermClosed = "TERM_CLOSED";

    /// <summary>Period code is unknown in configured calendar (D-SA3, Task 11).</summary>
    public const string PeriodUnknown = "PERIOD_UNKNOWN";

    /// <summary>Teacher is not assigned to the section or subject (D-SA6, Task 15).</summary>
    public const string NotAssigned = "NOT_ASSIGNED";
}

/// <summary>
/// Academic write intent model describing an attempted modification to academic data (D-SA11).
/// The cycle is omitted intentionally; it is always resolved from <see cref="IActorProvider"/>.
/// </summary>
/// <param name="Capability">Required academic capability.</param>
/// <param name="SchoolYear">Academic school year (e.g., "2026/2027").</param>
/// <param name="Section">Optional class section code (e.g., "3APIC-1").</param>
/// <param name="SubjectCode">Optional subject code (e.g., "MATH").</param>
/// <param name="TermCode">Optional term code (e.g., "1", "2").</param>
/// <param name="Date">Optional specific date for dated absences or events.</param>
/// <param name="Month">Optional month identifier for monthly aggregate records.</param>
public sealed record AcademicWriteIntent(
    Capability Capability,
    string SchoolYear,
    string? Section = null,
    string? SubjectCode = null,
    string? TermCode = null,
    DateOnly? Date = null,
    string? Month = null,
    long? StudentId = null,
    string? Operation = null,
    int? TeacherId = null,
    CorrectionOperation? RuleCorrection = null,
    int? GradeId = null,
    string? ProfileTabKey = null,
    int? AssignmentId = null,
    string? DocumentKey = null,
    string? TargetDigest = null,
    string? CycleCode = null,
    int? MovementId = null)
{
    private const string ReopenedRosterOperation = "student-roster-write";
    private const string ReopenedGradeEntryOperation = "grade-entry-write";
    private const string ReopenedImportOperation = "roster-or-grades-import";

    internal bool CanWriteDuringReopen =>
        (Capability == Capability.StudentsWrite && Operation == ReopenedRosterOperation)
        || (Capability == Capability.GradesWrite && Operation == ReopenedGradeEntryOperation)
        || (Capability == Capability.ImportWrite && Operation == ReopenedImportOperation);

    public static AcademicWriteIntent ForStudentRoster(string schoolYear) =>
        new(Capability.StudentsWrite, schoolYear, Operation: ReopenedRosterOperation);

    public static AcademicWriteIntent ForImport(ImportKind kind, string schoolYear) =>
        new(Capability.ImportWrite, schoolYear, Operation: kind is ImportKind.MassarStudents or ImportKind.Grades
            ? ReopenedImportOperation
            : null);

    public static AcademicWriteIntent ForGradeEntry(
        string schoolYear,
        string? section = null,
        string? subjectCode = null,
        string? termCode = null) =>
        new(Capability.GradesWrite, schoolYear, Section: section, SubjectCode: subjectCode,
            TermCode: termCode, Operation: ReopenedGradeEntryOperation);

    public static AcademicWriteIntent ForGrade(
        string schoolYear,
        string? section = null,
        string? subjectCode = null,
        string? termCode = null) =>
        new(Capability.GradesWrite, schoolYear, Section: section, SubjectCode: subjectCode, TermCode: termCode);

    public static AcademicWriteIntent ForAbsenceDate(
        string schoolYear,
        DateOnly date,
        string? section = null) =>
        new(Capability.AbsencesWrite, schoolYear, Section: section, Date: date);

    public static AcademicWriteIntent ForAbsenceMonth(
        string schoolYear,
        string month,
        string? section = null) =>
        new(Capability.AbsencesWrite, schoolYear, Section: section, Month: month);

    public static AcademicWriteIntent ForYear(
        Capability capability,
        string schoolYear) =>
        new(capability, schoolYear);
}

/// <summary>
/// Result of evaluating an academic write intent.
/// Used by view models for read-only cells/tooltips and by validators for import rows.
/// </summary>
public sealed record AcademicWriteDecision
{
    public bool IsAllowed { get; }
    public string? Code { get; }
    public string? Reason { get; }

    public bool IsRefused => !IsAllowed;

    private AcademicWriteDecision(bool isAllowed, string? code, string? reason)
    {
        IsAllowed = isAllowed;
        Code = code;
        Reason = reason;
    }

    public static AcademicWriteDecision Allowed { get; } = new(true, null, null);

    public static AcademicWriteDecision Refused(string code, string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        return new(false, code, reason);
    }
}

/// <summary>
/// Gate for academic data modifications (D-SA11).
/// Enforces capability, actor cycle, and closed year rules (and term/teaching scope in later tasks).
/// </summary>
public interface IAcademicWriteGuard
{
    /// <summary>
    /// Evaluates the intent against capability and calendar rules without throwing.
    /// </summary>
    AcademicWriteDecision Evaluate(AcademicWriteIntent intent);

    /// <summary>
    /// Enforces write prerequisites, throwing <see cref="AuthorizationException"/> or
    /// <see cref="BusinessRuleException"/> if refused. Returns the validated actor cycle.
    /// </summary>
    string Require(AcademicWriteIntent intent);

    /// <summary>
    /// Asynchronously ensures that the specified academic year is writable for the given capability.
    /// Throws <see cref="AuthorizationException"/> or <see cref="BusinessRuleException"/> if refused.
    /// </summary>
    Task EnsureWritableAsync(string schoolYear, Capability? capability = null, CancellationToken ct = default)
    {
        Require(new AcademicWriteIntent(capability ?? Capability.TimetableWrite, schoolYear));
        return Task.CompletedTask;
    }
}

/// <summary>
/// Default implementation of <see cref="IAcademicWriteGuard"/> (D-SA11, D-SA2).
/// </summary>
public sealed class AcademicWriteGuard : IAcademicWriteGuard
{
    public const string DefaultYearClosedReason = "الموسم الدراسي مغلق ولا يقبل التعديل.";
    public const string DefaultYearRequiredReason = "السنة الدراسية مطلوبة.";
    public const string DefaultForbiddenReason = "ليست لديك صلاحية لتنفيذ هذه العملية.";
    public const string DefaultCycleRequiredReason = "يجب تحديد السلك التعليمي.";
    internal const string DestinationSwitchingReason = "انتظر اكتمال تغيير السنة الدراسية أو السلك التعليمي.";

    private readonly IActorProvider _actorProvider;
    private readonly Func<ISchoolYearCalendarSnapshot?> _snapshotAccessor;
    private readonly TimeProvider _clock;
    private readonly ISessionSwitchGate? _switchGate;

    public AcademicWriteGuard(
        IActorProvider actorProvider,
        ISchoolYearCalendarSnapshot snapshot,
        TimeProvider? clock = null)
        : this(actorProvider, () => snapshot, clock)
    {
    }

    public AcademicWriteGuard(
        IActorProvider actorProvider,
        ISchoolCalendar calendar,
        TimeProvider? clock = null,
        ISessionSwitchGate? switchGate = null)
        : this(actorProvider, () => calendar.Snapshot, clock, switchGate)
    {
    }

    public AcademicWriteGuard(
        IActorProvider actorProvider,
        Func<ISchoolYearCalendarSnapshot?> snapshotAccessor,
        TimeProvider? clock = null,
        ISessionSwitchGate? switchGate = null)
    {
        ArgumentNullException.ThrowIfNull(actorProvider);
        ArgumentNullException.ThrowIfNull(snapshotAccessor);
        _actorProvider = actorProvider;
        _snapshotAccessor = snapshotAccessor;
        _clock = clock ?? TimeProvider.System;
        _switchGate = switchGate;
    }

    public AcademicWriteDecision Evaluate(AcademicWriteIntent intent)
    {
        ArgumentNullException.ThrowIfNull(intent);

        ActorContext actor;
        try
        {
            actor = _actorProvider.Current;
        }
        catch (AuthorizationException)
        {
            return AcademicWriteDecision.Refused(
                AuthorizationErrorCodes.AuthRequired,
                "يجب تسجيل الدخول أولاً.");
        }

        if (actor is null || !AccessPolicy.IsAllowed(actor, intent.Capability)) // Capability. delegation
        {
            return AcademicWriteDecision.Refused(
                AuthorizationErrorCodes.Forbidden,
                DefaultForbiddenReason);
        }

        if (string.IsNullOrWhiteSpace(actor.CycleCode))
        {
            return AcademicWriteDecision.Refused(
                AuthorizationErrorCodes.CycleRequired,
                DefaultCycleRequiredReason);
        }

        return EvaluateYear(intent, actor);
    }

    public string Require(AcademicWriteIntent intent)
    {
        ArgumentNullException.ThrowIfNull(intent);

        ActorContext actor = _actorProvider.Current;
        ArgumentNullException.ThrowIfNull(actor);

        AccessPolicy.Require(actor, intent.Capability); // Capability. delegation
        string cycle = AccessPolicy.RequireCycle(actor);

        AcademicWriteDecision decision = EvaluateYear(intent, actor);
        if (decision.IsRefused)
        {
            throw new BusinessRuleException(decision.Reason!, decision.Code!);
        }
        return cycle;
    }

    private AcademicWriteDecision EvaluateYear(AcademicWriteIntent intent, ActorContext actor)
    {
        if (_switchGate is { IsPreparing: true })
        {
            return AcademicWriteDecision.Refused(
                AcademicWriteGuardErrorCodes.DestinationSwitching, DestinationSwitchingReason);
        }

        string year;
        try
        {
            year = SchoolYearCalendar.ValidateSchoolYear(intent.SchoolYear);
        }
        catch (ArgumentException)
        {
            return AcademicWriteDecision.Refused(
                AcademicWriteGuardErrorCodes.InvalidSchoolYear, DefaultYearRequiredReason);
        }

        ISchoolYearCalendarSnapshot? snapshot = _snapshotAccessor();
        if (snapshot is null)
        {
            return AcademicWriteDecision.Refused(AcademicWriteGuardErrorCodes.YearClosed, DefaultYearClosedReason);
        }

        string currentYear = SchoolYearCalendar.FromTimeProvider(_clock);
        if (year != currentYear)
        {
            if (string.CompareOrdinal(year, currentYear) < 0
                && intent.CanWriteDuringReopen
                && snapshot.GetState(year, _clock.GetLocalNow()) == SchoolYearState.Reopened)
            {
                return AcademicWriteDecision.Allowed;
            }

            if (string.CompareOrdinal(year, currentYear) < 0
                && intent.Operation == StageRules.RuleCorrection.Operation
                && intent.Capability == Capability.RuleEdit
                && intent.RuleCorrection is { } ruleOperation
                && ruleOperation.Name == intent.Operation
                && ruleOperation.Capability == intent.Capability
                && ruleOperation.Target.EntityType == "RuleSet"
                && ruleOperation.SchoolYear == year
                && ruleOperation.CycleCode == actor.CycleCode
                && ConfirmedCorrection.Current is { } ruleConfirmation
                && ruleConfirmation.ActorId == actor.UserId
                && ruleConfirmation.Matches(ruleOperation))
            {
                return AcademicWriteDecision.Allowed;
            }

            if (string.CompareOrdinal(year, currentYear) < 0
                && intent.Operation == RulePackageCorrection.Operation
                && intent.Capability == Capability.RuleEdit
                && intent.RuleCorrection is { } packageOperation
                && packageOperation.Name == intent.Operation
                && packageOperation.Capability == intent.Capability
                && packageOperation.Target.EntityType == "RuleSet"
                && packageOperation.SchoolYear == year
                && packageOperation.CycleCode == actor.CycleCode
                && ConfirmedCorrection.Current is { } packageConfirmation
                && packageConfirmation.ActorId == actor.UserId
                && packageConfirmation.Matches(packageOperation))
            {
                return AcademicWriteDecision.Allowed;
            }

            if (string.CompareOrdinal(year, currentYear) < 0
                && intent.Operation == TeacherCorrection.Operation
                && intent.Capability == Capability.TeachersWrite
                && intent.TeacherId is int teacherId
                && ConfirmedCorrection.Current is { } teacherCorrection
                && teacherCorrection.Operation.Name == intent.Operation
                && teacherCorrection.Operation.Capability == intent.Capability
                && teacherCorrection.Operation.SchoolYear == year
                && teacherCorrection.ActorId == actor.UserId
                && teacherCorrection.Operation.CycleCode == actor.CycleCode
                && teacherCorrection.Operation.Target.EntityId == teacherId.ToString(System.Globalization.CultureInfo.InvariantCulture)
                && teacherCorrection.Operation.Target.EntityType == "Teacher"
                && teacherCorrection.Matches(teacherCorrection.Operation))
            {
                return AcademicWriteDecision.Allowed;
            }

            if (string.CompareOrdinal(year, currentYear) < 0
                && intent.Operation == StudentCommandService.CorrectStudentOperation
                && intent.Capability == Capability.StudentsWrite
                && intent.StudentId is long studentId
                && ConfirmedCorrection.Current is { } correction
                && correction.Operation.Name == intent.Operation
                && correction.Operation.Capability == intent.Capability
                && correction.Operation.SchoolYear == year
                && correction.ActorId == actor.UserId
                && correction.Operation.CycleCode == actor.CycleCode
                && correction.Operation.Target.EntityId == studentId.ToString(System.Globalization.CultureInfo.InvariantCulture)
                && correction.Operation.Target.EntityType == "Student"
                && correction.Matches(correction.Operation))
            {
                return AcademicWriteDecision.Allowed;
            }

            if (string.CompareOrdinal(year, currentYear) < 0
                && FetMappingCorrection.IsMappingOperation(intent.Operation)
                && intent.Capability == Capability.ImportWrite
                && ConfirmedCorrection.Current is { } mappingCorrection
                && mappingCorrection.Operation.Name == intent.Operation
                && mappingCorrection.Operation.Capability == intent.Capability
                && mappingCorrection.Operation.SchoolYear == year
                && mappingCorrection.ActorId == actor.UserId
                && mappingCorrection.Operation.CycleCode == actor.CycleCode
                && mappingCorrection.Operation.Target.EntityType == (intent.Operation == FetMappingCorrection.TeacherOperation ? "FetTeacherMapping" : "FetSectionMapping")
                && mappingCorrection.Matches(mappingCorrection.Operation))
            {
                return AcademicWriteDecision.Allowed;
            }

            if (string.CompareOrdinal(year, currentYear) < 0
                && intent.Operation == GradeCorrection.Operation
                && intent.Capability == Capability.GradesWrite
                && intent.GradeId is int gradeId
                && !string.IsNullOrWhiteSpace(intent.TargetDigest)
                && ConfirmedCorrection.Current is { } gradeCorrection
                && gradeCorrection.ActorId == actor.UserId
                && ConfirmedCorrectionMatching.MatchesOperation(
                    gradeCorrection,
                    ConfirmedCorrectionMatching.BuildOperation(
                        GradeCorrection.Operation,
                        year,
                        actor.CycleCode,
                        Capability.GradesWrite,
                        "GradeRecord",
                        gradeId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        relatedSection: intent.Section,
                        inputDigest: intent.TargetDigest)))
            {
                return AcademicWriteDecision.Allowed;
            }

            if (string.CompareOrdinal(year, currentYear) < 0
                && intent.Operation == GradeTeacherCorrection.Operation
                && intent.Capability == Capability.GradesWrite
                && intent.GradeId is int gradeTeacherId && gradeTeacherId > 0
                && intent.CycleCode == actor.CycleCode
                && AccessPolicy.IsAllowed(actor, Capability.TeachersWrite)
                && Pencil2.Application.Teachers.AssignmentReviewService.IsManager(actor)
                && !string.IsNullOrWhiteSpace(intent.TargetDigest)
                && ConfirmedCorrection.Current is { } gradeTeacherCorrection
                && gradeTeacherCorrection.ActorId == actor.UserId
                && ConfirmedCorrectionMatching.MatchesOperation(
                    gradeTeacherCorrection,
                    ConfirmedCorrectionMatching.BuildOperation(
                        GradeTeacherCorrection.Operation,
                        year,
                        actor.CycleCode,
                        Capability.GradesWrite,
                        "GradeRecord",
                        gradeTeacherId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        relatedSection: intent.Section,
                        inputDigest: intent.TargetDigest)))
            {
                return AcademicWriteDecision.Allowed;
            }

            if (string.CompareOrdinal(year, currentYear) < 0
                && intent.Operation == StudentMovementCorrection.Operation
                && intent.Capability == Capability.StudentsWrite
                && intent.StudentId is > 0
                && intent.MovementId is > 0
                && intent.CycleCode == actor.CycleCode
                && !string.IsNullOrWhiteSpace(intent.TargetDigest)
                && ConfirmedCorrection.Current is { } movementCorrection
                && movementCorrection.ActorId == actor.UserId
                && movementCorrection.Matches(new CorrectionOperation(
                    StudentMovementCorrection.Operation, year, actor.CycleCode, Capability.StudentsWrite,
                    new CorrectionTarget(nameof(Domain.Students.StudentMovement),
                        intent.MovementId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        RelatedSection: intent.Section, InputDigest: intent.TargetDigest))))
            {
                return AcademicWriteDecision.Allowed;
            }

            if (string.CompareOrdinal(year, currentYear) < 0
                && intent.Operation == AbsenceCorrection.Operation
                && intent.Capability == Capability.AbsencesWrite
                && intent.StudentId is long absenceStudentId
                && intent.Date is DateOnly absenceDate
                && ConfirmedCorrection.Current is { } absenceCorrection
                && absenceCorrection.Operation.Name == AbsenceCorrection.Operation
                && absenceCorrection.Operation.Capability == Capability.AbsencesWrite
                && absenceCorrection.Operation.SchoolYear == year
                && absenceCorrection.ActorId == actor.UserId
                && absenceCorrection.Operation.CycleCode == actor.CycleCode
                && absenceCorrection.Operation.Target.EntityType == "AbsenceDay"
                && absenceCorrection.Operation.Target.EntityId == string.Concat(
                    absenceStudentId.ToString(System.Globalization.CultureInfo.InvariantCulture), ":",
                    absenceDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture))
                && absenceCorrection.Operation.Target.RelatedSection == intent.Section
                && absenceCorrection.Matches(absenceCorrection.Operation))
            {
                return AcademicWriteDecision.Allowed;
            }

            if (string.CompareOrdinal(year, currentYear) < 0
                && intent.Operation == StudentFileCorrection.Operation
                && intent.Capability == Capability.StudentFilesWrite
                && intent.StudentId is long studentFileStudentId
                && intent.DocumentKey is string documentKey
                && ConfirmedCorrection.Current is { } fileCorrection
                && fileCorrection.Operation.Name == StudentFileCorrection.Operation
                && fileCorrection.Operation.Capability == Capability.StudentFilesWrite
                && fileCorrection.Operation.SchoolYear == year
                && fileCorrection.ActorId == actor.UserId
                && intent.CycleCode == actor.CycleCode
                && fileCorrection.Operation.CycleCode == actor.CycleCode
                && fileCorrection.Operation.Target.EntityType == "StudentFile"
                && fileCorrection.Operation.Target.EntityId == string.Concat(
                    studentFileStudentId.ToString(System.Globalization.CultureInfo.InvariantCulture), ":", documentKey)
                && !string.IsNullOrWhiteSpace(intent.TargetDigest)
                && fileCorrection.Operation.Target.InputDigest == intent.TargetDigest
                && fileCorrection.Matches(new CorrectionOperation(
                    StudentFileCorrection.Operation,
                    year,
                    actor.CycleCode,
                    Capability.StudentFilesWrite,
                    new CorrectionTarget(
                        "StudentFile",
                        string.Concat(studentFileStudentId.ToString(System.Globalization.CultureInfo.InvariantCulture), ":", documentKey),
                        InputDigest: intent.TargetDigest))))
            {
                return AcademicWriteDecision.Allowed;
            }

            if (string.CompareOrdinal(year, currentYear) < 0
                && intent.Operation == ProfileCorrection.Operation
                && intent.Capability == Capability.ProfileWrite
                && intent.StudentId is > 0
                && intent.ProfileTabKey is string tabKey
                && intent.CycleCode == actor.CycleCode
                && !string.IsNullOrWhiteSpace(intent.TargetDigest)
                && ConfirmedCorrection.Current is { } profileCorrection
                && profileCorrection.ActorId == actor.UserId
                && profileCorrection.Matches(new CorrectionOperation(
                    ProfileCorrection.Operation, year, actor.CycleCode, Capability.ProfileWrite,
                    new CorrectionTarget("StudentProfileData",
                        string.Concat(intent.StudentId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture), ":", tabKey),
                        InputDigest: intent.TargetDigest))))
            {
                return AcademicWriteDecision.Allowed;
            }

            if (string.CompareOrdinal(year, currentYear) < 0
                && intent.Operation == AffiliationCorrection.Operation
                && intent.Capability == Capability.TeachersWrite
                && intent.TeacherId is > 0
                && !string.IsNullOrWhiteSpace(intent.CycleCode)
                && !string.IsNullOrWhiteSpace(intent.TargetDigest)
                && ConfirmedCorrection.Current is { } affCorrection
                && affCorrection.ActorId == actor.UserId
                && affCorrection.Matches(new CorrectionOperation(
                    AffiliationCorrection.Operation, year, actor.CycleCode, Capability.TeachersWrite,
                    new CorrectionTarget("TeacherCycleAffiliation",
                        string.Concat(intent.TeacherId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture), ":", intent.CycleCode),
                        InputDigest: intent.TargetDigest))))
            {
                return AcademicWriteDecision.Allowed;
            }

            if (string.CompareOrdinal(year, currentYear) < 0
                && intent.Operation == AssignmentCorrection.Operation
                && intent.Capability == Capability.TeachersWrite
                && intent.AssignmentId is > 0
                && AssignmentReviewService.IsManager(actor)
                && !string.IsNullOrWhiteSpace(intent.TargetDigest)
                && ConfirmedCorrection.Current is { } assignCorrection
                && assignCorrection.ActorId == actor.UserId
                && assignCorrection.Matches(new CorrectionOperation(
                    AssignmentCorrection.Operation, year, actor.CycleCode, Capability.TeachersWrite,
                    new CorrectionTarget("TeacherTeachingAssignment",
                        intent.AssignmentId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        InputDigest: intent.TargetDigest))))
            {
                return AcademicWriteDecision.Allowed;
            }

            if (snapshot.IsClosed(year))
            {
                return AcademicWriteDecision.Refused(AcademicWriteGuardErrorCodes.YearClosed, DefaultYearClosedReason);
            }

            return AcademicWriteDecision.Refused(
                AcademicWriteGuardErrorCodes.NonCurrentYear, "لا يسمح بتعديل سنة غير السنة الدراسية الحالية دون تصحيح مصرح به.");
        }

        return snapshot.IsClosed(year)
            ? AcademicWriteDecision.Refused(AcademicWriteGuardErrorCodes.YearClosed, DefaultYearClosedReason)
            : AcademicWriteDecision.Allowed;
    }

    public Task EnsureWritableAsync(string schoolYear, Capability? capability = null, CancellationToken ct = default)
    {
        Require(new AcademicWriteIntent(capability ?? Capability.TimetableWrite, schoolYear));
        return Task.CompletedTask;
    }
}
