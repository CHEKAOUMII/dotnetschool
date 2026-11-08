using Pencil2.Application.Calendar;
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
    string? Month = null)
{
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

    private readonly IActorProvider _actorProvider;
    private readonly Func<ISchoolYearCalendarSnapshot?> _snapshotAccessor;

    public AcademicWriteGuard(
        IActorProvider actorProvider,
        ISchoolYearCalendarSnapshot snapshot)
        : this(actorProvider, () => snapshot)
    {
    }

    public AcademicWriteGuard(
        IActorProvider actorProvider,
        ISchoolCalendar calendar)
        : this(actorProvider, () => calendar.Snapshot)
    {
    }

    public AcademicWriteGuard(
        IActorProvider actorProvider,
        Func<ISchoolYearCalendarSnapshot?> snapshotAccessor)
    {
        ArgumentNullException.ThrowIfNull(actorProvider);
        ArgumentNullException.ThrowIfNull(snapshotAccessor);
        _actorProvider = actorProvider;
        _snapshotAccessor = snapshotAccessor;
    }

    public AcademicWriteDecision Evaluate(AcademicWriteIntent intent)
    {
        ArgumentNullException.ThrowIfNull(intent);

        ActorContext actor;
        try
        {
            actor = _actorProvider.Current;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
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

        if (string.IsNullOrWhiteSpace(intent.SchoolYear))
        {
            return AcademicWriteDecision.Refused(
                AcademicWriteGuardErrorCodes.InvalidSchoolYear,
                DefaultYearRequiredReason);
        }

        ISchoolYearCalendarSnapshot? snapshot = _snapshotAccessor();
        if (snapshot is null || snapshot.IsClosed(intent.SchoolYear))
        {
            return AcademicWriteDecision.Refused(
                AcademicWriteGuardErrorCodes.YearClosed,
                DefaultYearClosedReason);
        }

        return AcademicWriteDecision.Allowed;
    }

    public string Require(AcademicWriteIntent intent)
    {
        ArgumentNullException.ThrowIfNull(intent);

        ActorContext actor = _actorProvider.Current;
        ArgumentNullException.ThrowIfNull(actor);

        AccessPolicy.Require(actor, intent.Capability); // Capability. delegation
        string cycle = AccessPolicy.RequireCycle(actor);

        if (string.IsNullOrWhiteSpace(intent.SchoolYear))
        {
            throw new BusinessRuleException(
                DefaultYearRequiredReason,
                AcademicWriteGuardErrorCodes.InvalidSchoolYear);
        }

        ISchoolYearCalendarSnapshot? snapshot = _snapshotAccessor();
        if (snapshot is null || snapshot.IsClosed(intent.SchoolYear))
        {
            throw new BusinessRuleException(
                DefaultYearClosedReason,
                AcademicWriteGuardErrorCodes.YearClosed);
        }

        return cycle;
    }

    public Task EnsureWritableAsync(string schoolYear, Capability? capability = null, CancellationToken ct = default)
    {
        Require(new AcademicWriteIntent(capability ?? Capability.TimetableWrite, schoolYear));
        return Task.CompletedTask;
    }
}
