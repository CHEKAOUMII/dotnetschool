// M6 staff ops (absences, attendance, compensation, performance) + M10 small
// domains (inspectors, events, tags, notifications).
// Spec: main/ipc/teacher-absences.js, staffAttendance.js, compensation.js,
// daily-report.js, inspectors.js, system-tags.js, notifications.js.

using Pencil2.Application.Auth;
using Pencil2.Domain.Teachers;

namespace Pencil2.Application.Teachers;

public interface IStaffRecordsRepository
{
    IReadOnlyList<TeacherAbsence> ListAbsences(int teacherId, string schoolYear,
        CancellationToken ct = default);
    void AddAbsence(TeacherAbsence absence, CancellationToken ct = default);
    void DeleteAbsence(int id, CancellationToken ct = default);

    IReadOnlyList<StaffAttendanceDay> ListAttendance(string schoolYear, DateOnly day,
        CancellationToken ct = default);
    void UpsertAttendance(StaffAttendanceDay day, CancellationToken ct = default);

    IReadOnlyList<CompensationEntry> ListCompensation(int teacherId, string schoolYear,
        CancellationToken ct = default);
    void AddCompensation(CompensationEntry entry, CancellationToken ct = default);
    void SetCompensationStatus(int id, string status, CancellationToken ct = default);

    IReadOnlyList<TeacherPerformance> ListPerformance(int teacherId, string schoolYear,
        CancellationToken ct = default);
    void UpsertPerformance(TeacherPerformance performance, CancellationToken ct = default);
}

public sealed class StaffRecordsService
{
    private readonly IStaffRecordsRepository _repo;
    private readonly IActorProvider _actor;

    public StaffRecordsService(IStaffRecordsRepository repo, IActorProvider actor)
    {
        ArgumentNullException.ThrowIfNull(repo);
        ArgumentNullException.ThrowIfNull(actor);
        _repo = repo;
        _actor = actor;
    }

    public string? AddAbsence(TeacherAbsence absence, CancellationToken ct = default)
    {
        AccessPolicy.Require(_actor.Current, Capability.StaffWrite);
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

    public void DeleteAbsence(int id, CancellationToken ct = default)
    {
        AccessPolicy.Require(_actor.Current, Capability.StaffWrite);
        _repo.DeleteAbsence(id, ct);
    }

    public string? UpsertAttendance(StaffAttendanceDay day, CancellationToken ct = default)
    {
        AccessPolicy.Require(_actor.Current, Capability.StaffWrite);
        if (day.TeacherId <= 0)
        {
            return "الأستاذ غير موجود";
        }

        if (day.CheckIn.HasValue && day.CheckOut.HasValue && day.CheckOut < day.CheckIn)
        {
            return "وقت الخروج يجب أن يكون بعد وقت الدخول";
        }

        _repo.UpsertAttendance(day, ct);
        return null;
    }

    public string? AddCompensation(CompensationEntry entry, CancellationToken ct = default)
    {
        AccessPolicy.Require(_actor.Current, Capability.StaffWrite);
        if (entry.TeacherId <= 0)
        {
            return "الأستاذ غير موجود";
        }

        if (entry.Hours <= 0)
        {
            return "عدد الساعات يجب أن يكون موجبا";
        }

        if (string.IsNullOrWhiteSpace(entry.Kind))
        {
            return "نوع التعويض مطلوب";
        }

        _repo.AddCompensation(entry, ct);
        return null;
    }

    public void SetCompensationStatus(int id, string status, CancellationToken ct = default)
    {
        AccessPolicy.Require(_actor.Current, Capability.StaffWrite);
        ArgumentException.ThrowIfNullOrWhiteSpace(status);
        _repo.SetCompensationStatus(id, status, ct);
    }

    public void UpsertPerformance(TeacherPerformance performance, CancellationToken ct = default)
    {
        AccessPolicy.Require(_actor.Current, Capability.StaffWrite);
        ArgumentException.ThrowIfNullOrWhiteSpace(performance.SchoolYear);
        _repo.UpsertPerformance(performance, ct);
    }
}

public interface ISmallDomainRepository
{
    IReadOnlyList<Inspector> ListInspectors(string schoolYear, CancellationToken ct = default);
    void UpsertInspector(Inspector inspector, CancellationToken ct = default);
    void DeleteInspector(int id, CancellationToken ct = default);

    IReadOnlyList<SchoolEvent> ListEvents(string schoolYear, CancellationToken ct = default);
    void UpsertEvent(SchoolEvent schoolEvent, CancellationToken ct = default);
    void DeleteEvent(int id, CancellationToken ct = default);

    IReadOnlyList<SystemTag> ListTags(CancellationToken ct = default);
    void UpsertTag(SystemTag tag, CancellationToken ct = default);
    void DeleteTag(int id, CancellationToken ct = default);

    IReadOnlyList<Notification> ListNotifications(bool unreadOnly, CancellationToken ct = default);
    void AddNotification(Notification notification, CancellationToken ct = default);
    void MarkRead(int id, CancellationToken ct = default);
}

/// <summary>M10 small-domain CRUDs + local notification dispatcher.</summary>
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

    public string? UpsertInspector(Inspector inspector, CancellationToken ct = default)
    {
        AccessPolicy.Require(_actor.Current, Capability.StaffWrite);
        if (string.IsNullOrWhiteSpace(inspector.FullName))
        {
            return "اسم المفتش مطلوب";
        }

        _repo.UpsertInspector(inspector, ct);
        return null;
    }

    public string? UpsertTag(SystemTag tag, CancellationToken ct = default)
    {
        AccessPolicy.Require(_actor.Current, Capability.StaffWrite);
        if (string.IsNullOrWhiteSpace(tag.Name))
        {
            return "اسم الوسم مطلوب";
        }

        _repo.UpsertTag(tag, ct);
        return null;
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
