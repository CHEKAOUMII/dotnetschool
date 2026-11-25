using System.Collections.Immutable;
using Pencil2.App.Common.Documents;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Timetable;

namespace Pencil2.App.Timetable.Output;

public sealed record TimetablePdfActivity(string Id, string Teacher, string Subject, string Groups, string Room,
    string Day, DayPeriod DayPeriod, int StartPeriodIndex, int Duration, bool HasClash,
    ImmutableArray<string> Classes, ImmutableArray<string> GroupLabels);

public sealed record TimetablePdfRedistributionRow(string FormattedGroup, string SubjectName,
    string OriginalTeacherLabel, string TargetTeacher, int WeeklyPeriodsCount, ImmutableArray<string> TimeChips);

public sealed record TimetablePdfSnapshot(string SchoolYear, string CycleCode, TimetableOutputKind Kind,
    string ResourceHeading, bool HasUnsavedChanges, DateTimeOffset CapturedAt,
    ImmutableArray<TimetablePdfActivity> Activities, ImmutableArray<TimetablePdfRedistributionRow> RedistributionRows,
    PdfInputSize InputSize,
    DocumentBrandingSnapshot? Branding = null,
    bool ShowSeal = false)
{
    public static TimetablePdfSnapshot Capture(TimetablePrintRequest request, DateTimeOffset capturedAt)
    {
        ArgumentNullException.ThrowIfNull(request);
        int items = request.Kind == TimetableOutputKind.Redistribution
            ? request.RedistributionRows.Count : request.Document.Activities.Count(activity => Matches(activity, request));
        DocumentOutputService.CheckInputSize(new(items, 0));
        string heading = request.Kind == TimetableOutputKind.Teacher
            ? request.Document.ResolveTeacher(request.ResourceLabel).GetSafeDisplayName() : request.ResourceLabel;
        var clashes = (request.Validation?.Violations ?? []).Where(v => v.Kind is TimetableViolationKind.TeacherOverlap
            or TimetableViolationKind.StudentGroupOverlap or TimetableViolationKind.RoomOverlap).ToArray();
        var activities = request.Document.Activities.Where(a => Matches(a, request)).Select(a => new TimetablePdfActivity(
            a.Id, (a.Teacher ?? request.Document.ResolveTeacher(a.TeacherKey)).GetSafeDisplayName(), a.Subject.SubjectName,
            a.StudentGroups.Count > 0 ? string.Join(" + ", a.StudentGroups.Select(g => g.FormattedLabel)) : a.StudentsLabel,
            a.Room.OriginalLabel, a.Span.Day, a.Span.Period, a.Span.StartPeriodIndex, a.Span.Duration,
            clashes.Any(v => v.ActivityId == a.Id || v.ConflictingActivityId == a.Id),
            a.Classes.ToImmutableArray(), a.StudentGroups.Select(g => g.FormattedLabel).ToImmutableArray())).ToImmutableArray();
        var rows = request.RedistributionRows.Select(r => new TimetablePdfRedistributionRow(r.FormattedGroup, r.SubjectName,
            r.OriginalTeacherLabel, r.TargetTeacher?.DisplayName ?? r.AssignedTeacherName ?? "—", r.WeeklyPeriodsCount,
            r.TimeChips.ToImmutableArray())).ToImmutableArray();
        int chars = request.SchoolYear.Length + request.CycleCode.Length + heading.Length
            + activities.Sum(a => a.Id.Length + a.Teacher.Length + a.Subject.Length + a.Groups.Length + a.Room.Length + a.Day.Length
                + a.Classes.Sum(s => s.Length) + a.GroupLabels.Sum(s => s.Length))
            + rows.Sum(r => r.FormattedGroup.Length + r.SubjectName.Length + r.OriginalTeacherLabel.Length + r.TargetTeacher.Length
                + r.TimeChips.Sum(s => s.Length));
        return new(request.SchoolYear, request.CycleCode, request.Kind, heading, request.HasUnsavedChanges, capturedAt,
            activities, rows, new PdfInputSize(activities.Length + rows.Length, chars), request.Branding, request.ShowSeal);
    }

    private static bool Matches(TimetableActivity activity, TimetablePrintRequest request) => request.Kind switch
    {
        TimetableOutputKind.Teacher => string.Equals(activity.TeacherKey, request.ResourceLabel, StringComparison.OrdinalIgnoreCase),
        TimetableOutputKind.Class => activity.StudentGroups.Any(g => g.Overlaps(StudentGroupReference.Parse(request.ResourceLabel))),
        TimetableOutputKind.Room => activity.Room.NormalizedKey == RoomIdentity.NormalizeRoomKey(request.ResourceLabel),
        _ => false,
    };
}
