// M6 staff ops (teacher absences) + M10 small domains (school events, notifications).
// Spec: main/ipc/teacher-absences.js, school-events.js, notifications.js.
// The speculative sync operations (check-in attendance, compensation, performance)
// are retired — they never had tables; the async staff-section ports
// (Application/Staff/StaffPorts.cs) replace them (rebuild plan §4.1/§4.2).
// Inspector and system-tag CRUD moved to the async IInspectorRepository /
// ITagNoteRepository ports as well; only events and notifications remain here.

using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Application.Staff;
using Pencil2.Domain.Teachers;

namespace Pencil2.Application.Teachers;

public interface IStaffRecordsRepository
{
    IReadOnlyList<TeacherAbsence> ListAbsences(int teacherId, string schoolYear,
        CancellationToken ct = default);
    void AddAbsence(TeacherAbsence absence, CancellationToken ct = default);
    void DeleteAbsence(int id, CancellationToken ct = default);
}

public sealed class StaffRecordsService
{
    private readonly IStaffRecordsRepository _repo;
    private readonly IActorProvider _actor;
    private readonly IAcademicWriteGuard _guard;
    private readonly ISchoolYearProvider? _schoolYears;

    public StaffRecordsService(
        IStaffRecordsRepository repo,
        IActorProvider actor,
        IAcademicWriteGuard? guard = null,
        ISchoolYearProvider? schoolYears = null)
    {
        ArgumentNullException.ThrowIfNull(repo);
        ArgumentNullException.ThrowIfNull(actor);
        _repo = repo;
        _actor = actor;
        _guard = guard ?? new AcademicWriteGuard(actor, () => PermissiveSchoolYearCalendarSnapshot.Instance);
        _schoolYears = schoolYears;
    }

    [ReadOnlyOperation]
    public IReadOnlyList<TeacherAbsence> ListAbsences(int teacherId, string schoolYear, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        return _repo.ListAbsences(teacherId, schoolYear, ct);
    }

    public string? AddAbsence(TeacherAbsence absence, CancellationToken ct = default)
    {
        _guard.Require(AcademicWriteIntent.ForYear(Capability.StaffWrite, absence.SchoolYear));
        if (absence.TeacherId <= 0)
        {
            return "الأستاذ غير موجود";
        }

        if (absence.Hours <= 0)
        {
            return "عدد الساعات يجب أن يكون موجبا";
        }

        if (string.IsNullOrWhiteSpace(absence.SchoolYear))
        {
            return "الموسم الدراسي مطلوب";
        }

        _repo.AddAbsence(absence, ct);
        return null;
    }

    public async Task DeleteAbsenceAsync(int id, string? schoolYear = null, CancellationToken ct = default)
    {
        string? year = !string.IsNullOrWhiteSpace(schoolYear)
            ? schoolYear
            : _schoolYears is null ? null : await _schoolYears.GetActiveAsync(ct).ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(year))
        {
            _guard.Require(AcademicWriteIntent.ForYear(Capability.StaffWrite, year));
        }
        else
        {
            AccessPolicy.Require(_actor.Current, Capability.StaffWrite);
        }

        _repo.DeleteAbsence(id, ct);
    }
}

public interface ISmallDomainRepository
{
    IReadOnlyList<SchoolEvent> ListEvents(string schoolYear, CancellationToken ct = default);
    void UpsertEvent(SchoolEvent schoolEvent, CancellationToken ct = default);
    void DeleteEvent(int id, CancellationToken ct = default);

    IReadOnlyList<Notification> ListNotifications(bool unreadOnly, CancellationToken ct = default);
    void AddNotification(Notification notification, CancellationToken ct = default);
    void MarkRead(int id, CancellationToken ct = default);
}

/// <summary>M10 small-domain CRUDs + local notification dispatcher (events + notifications only;
/// inspectors and system tags moved to the async staff-section ports).</summary>
public sealed class SmallDomainService
{
    private readonly ISmallDomainRepository _repo;
    private readonly IActorProvider _actor;
    private readonly TimeProvider _clock;

    public SmallDomainService(
        ISmallDomainRepository repo, IActorProvider actor, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(repo);
        ArgumentNullException.ThrowIfNull(actor);
        _repo = repo;
        _actor = actor;
        _clock = clock ?? TimeProvider.System;
    }

    public void Notify(string title, string? body, string? mention, long? actorUserId,
        CancellationToken ct = default)
    {
        AccessPolicy.Require(_actor.Current, Capability.StaffWrite);
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        _repo.AddNotification(new Notification
        {
            Title = title.Trim(),
            Body = body,
            Mention = mention,
            ActorUserId = actorUserId,
            CreatedAt = _clock.GetUtcNow().UtcDateTime
        }, ct);
    }

    public void MarkRead(int id, CancellationToken ct = default)
    {
        AccessPolicy.Require(_actor.Current, Capability.StaffWrite);
        _repo.MarkRead(id, ct);
    }
}
