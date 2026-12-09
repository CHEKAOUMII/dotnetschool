using Pencil2.App.Common.Session;
using Pencil2.Application.Auth;
using Pencil2.Application.Timetable;
using Pencil2.Contracts;
using Pencil2.Domain.Common;

namespace Pencil2.App.Timetable;

/// <summary>
/// Pilot replacement for <see cref="ITimetableQuery"/> backed by the scoped
/// <c>/api/v1/timetable/screen</c> server endpoint via <see cref="ITimetableReadSliceSource"/>.
/// Preserves <see cref="JsonTimetableQuery"/> <see cref="LessonCell"/> mapping semantics
/// for section/class, teacher, and room views without reading local SQLite.
/// </summary>
public sealed class PilotTimetableQuery(
    ITimetableReadSliceSource remoteSource,
    ISchoolYearProvider schoolYearProvider,
    ICycleProvider cycleProvider) : ITimetableQuery
{
    private readonly ITimetableReadSliceSource _remoteSource =
        remoteSource ?? throw new ArgumentNullException(nameof(remoteSource));
    private readonly ISchoolYearProvider _schoolYearProvider =
        schoolYearProvider ?? throw new ArgumentNullException(nameof(schoolYearProvider));
    private readonly ICycleProvider _cycleProvider =
        cycleProvider ?? throw new ArgumentNullException(nameof(cycleProvider));

    public async Task<IReadOnlyList<LessonCell>> GetLessonsAsync(
        TimetableViewKind view,
        string key,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return [];
        }

        string viewKind = view switch
        {
            TimetableViewKind.Class => TimetableReadScopeKinds.Section,
            TimetableViewKind.Teacher => TimetableReadScopeKinds.Teacher,
            TimetableViewKind.Room => TimetableReadScopeKinds.Room,
            _ => throw new BusinessRuleException(
                "نوع عرض استعمال الزمن غير مدعوم.",
                "PILOT_TIMETABLE_SCOPE_NOT_SUPPORTED"),
        };

        string? schoolYear = await _schoolYearProvider.GetActiveAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(schoolYear))
        {
            return [];
        }

        string? cycleCode = await _cycleProvider.GetActiveAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(cycleCode))
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.CycleRequired,
                AcademicWriteGuard.DefaultCycleRequiredReason);
        }

        string trimmedYear = schoolYear.Trim();
        string trimmedCycle = cycleCode.Trim();
        TimetableReadScreenResponse response = await _remoteSource.LoadScreenAsync(
            trimmedYear,
            trimmedCycle,
            viewKind,
            key.Trim(),
            autoSelectDefault: false,
            ct).ConfigureAwait(false);

        if (!string.Equals(response.CycleCode, trimmedCycle, StringComparison.Ordinal)
            || !string.Equals(response.SchoolYear, trimmedYear, StringComparison.Ordinal)
            || !string.Equals(response.ViewKind, viewKind, StringComparison.Ordinal))
        {
            throw new BusinessRuleException(
                "استجابة الخادم لا تطابق نطاق العرض أو السلك التعليمي أو سنة الجلسة.",
                "PILOT_SCOPE_MISMATCH");
        }

        return TimetableReadSliceMapper.ToLessonCells(response.Activities, isClassView: view == TimetableViewKind.Class);
    }
}

internal static class TimetableReadSliceMapper
{
    public static IReadOnlyList<LessonCell> ToLessonCells(
        IReadOnlyList<ScopedTimetableActivityDto> activities,
        bool isClassView)
    {
        if (activities.Count == 0)
        {
            return [];
        }

        List<LessonCell> results = [];
        foreach (ScopedTimetableActivityDto activity in activities)
        {
            if (activity.DayIndex < 0 || activity.DayIndex > 5)
            {
                continue;
            }

            DayPeriod period = ParsePeriod(activity.Period);
            IReadOnlyList<ScopedStudentGroupDto> groupsToEmit = isClassView
                ? activity.MatchedStudentGroups
                : activity.StudentGroups;

            for (int i = 0; i < activity.Duration; i++)
            {
                int order = activity.StartPeriodIndex + i;
                string slotKey = $"H{order}";

                if (groupsToEmit.Count > 0)
                {
                    foreach (ScopedStudentGroupDto group in groupsToEmit)
                    {
                        results.Add(new LessonCell(
                            DayIndex: activity.DayIndex,
                            Period: period,
                            SlotKey: slotKey,
                            SlotOrder: order,
                            Section: group.FormattedLabel,
                            Subject: activity.SubjectName,
                            TeacherKey: activity.TeacherDisplayName,
                            Room: activity.RoomLabel,
                            CanonicalClassName: group.ClassName,
                            Subgroup: group.Subgroup,
                            OriginalSourceSection: group.OriginalLabel,
                            JointSections: activity.JointSections,
                            ActivityId: activity.ActivityId));
                    }
                }
                else
                {
                    results.Add(new LessonCell(
                        DayIndex: activity.DayIndex,
                        Period: period,
                        SlotKey: slotKey,
                        SlotOrder: order,
                        Section: activity.StudentsLabel,
                        Subject: activity.SubjectName,
                        TeacherKey: activity.TeacherDisplayName,
                        Room: activity.RoomLabel,
                        CanonicalClassName: activity.StudentsLabel,
                        Subgroup: null,
                        OriginalSourceSection: activity.StudentsLabel,
                        JointSections: activity.JointSections,
                        ActivityId: activity.ActivityId));
                }
            }
        }

        return results;
    }

    public static (TimetableDocument Document, IReadOnlyList<TimetableActivity> Activities) ToDomainActivities(
        IReadOnlyList<ScopedTimetableActivityDto> dtos)
    {
        Dictionary<string, TimetableTeacherMeta> teacherMeta = new(StringComparer.Ordinal);
        List<TimetableActivity> activities = new(dtos.Count);

        foreach (ScopedTimetableActivityDto dto in dtos)
        {
            DayPeriod period = ParsePeriod(dto.Period);
            TimetableSpan span = TimetableSpan.TryCreate(dto.Day, period, dto.StartSlot, dto.Duration, out TimetableSpan? parsedSpan, out _)
                && parsedSpan is not null
                    ? parsedSpan
                    : TimetableSpan.CreateUnchecked(dto.Day, period, dto.StartSlot, dto.Duration);

            TeacherIdentity teacher = new(
                dto.TeacherKey,
                dto.TeacherId,
                dto.TeacherDisplayName,
                dto.TeacherDisplayName,
                matchStatus: dto.TeacherId.HasValue ? "matched" : "unmatched");

            if (!teacherMeta.ContainsKey(dto.TeacherKey))
            {
                teacherMeta[dto.TeacherKey] = new TimetableTeacherMeta
                {
                    Key = dto.TeacherKey,
                    TeacherId = dto.TeacherId,
                    DisplayName = dto.TeacherDisplayName,
                    TeacherName = dto.TeacherDisplayName,
                    MatchStatus = teacher.MatchStatus,
                };
            }

            IReadOnlyList<StudentGroupReference> groups = dto.StudentGroups
                .Select(g => new StudentGroupReference(g.ClassName, g.Subgroup, g.OriginalLabel))
                .ToArray();

            RoomIdentity room = string.IsNullOrWhiteSpace(dto.RoomLabel)
                ? RoomIdentity.Unassigned
                : RoomIdentity.Create(dto.RoomLabel);

            ActivitySourceMetadata sourceMetadata = string.IsNullOrWhiteSpace(dto.SourceActivityId)
                ? ActivitySourceMetadata.None
                : ActivitySourceMetadata.FromFet(dto.SourceActivityId, null);

            activities.Add(new TimetableActivity(
                id: dto.ActivityId,
                teacherKey: dto.TeacherKey,
                subject: new SubjectIdentity(dto.SubjectCode, dto.SubjectName),
                studentsLabel: dto.StudentsLabel,
                room: room,
                span: span,
                teacher: teacher,
                studentGroups: groups,
                sourceMetadata: sourceMetadata));
        }

        TimetableDocument doc = new()
        {
            Activities = activities,
            TeacherMetaByKey = teacherMeta,
        };

        return (doc, activities);
    }

    private static DayPeriod ParsePeriod(string? period) =>
        string.Equals(period, nameof(DayPeriod.Afternoon), StringComparison.OrdinalIgnoreCase)
            ? DayPeriod.Afternoon
            : DayPeriod.Morning;
}
