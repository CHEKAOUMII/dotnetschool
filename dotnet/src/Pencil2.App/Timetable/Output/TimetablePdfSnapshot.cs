using System.Collections.Immutable;
using Pencil2.App.Common.Documents;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Timetable;

namespace Pencil2.App.Timetable.Output;

public sealed record TimetablePdfActivity(string Id, string Teacher, string Subject, string Groups, string Room,
    string Day, DayPeriod DayPeriod, int StartPeriodIndex, int Duration, bool HasClash,
    ImmutableArray<string> Classes, ImmutableArray<string> GroupLabels)
{
    internal ImmutableArray<string> Subgroups { get; init; }
    internal IEnumerable<string> ClassSubgroups => Subgroups.IsDefault
        ? GroupLabels.Select(label => StudentGroupReference.Parse(label).Subgroup)
            .OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)
        : Subgroups;
}

public sealed record TimetablePdfRedistributionRow(string FormattedGroup, string SubjectName,
    string OriginalTeacherLabel, string TargetTeacher, int WeeklyPeriodsCount, ImmutableArray<string> TimeChips);

public sealed record TimetablePdfSnapshot(string SchoolYear, string CycleCode, TimetableOutputKind Kind,
    string ResourceHeading, bool HasUnsavedChanges, DateTimeOffset CapturedAt,
    ImmutableArray<TimetablePdfActivity> Activities, ImmutableArray<TimetablePdfRedistributionRow> RedistributionRows,
    PdfInputSize InputSize,
    DocumentBrandingSnapshot? Branding = null,
    bool ShowSeal = false) : IDocumentOutputSnapshot
{
    internal const string RedistributionTitle = "إعادة توزيع أقسام المادة";
    internal const string SavedVersion = "نسخة محفوظة";

    public string DocumentSchoolYear => SchoolYear;
    public int RowCount => Kind == TimetableOutputKind.Redistribution
        ? RedistributionRows.Length
        : Activities.Length;

    public string Context { get; init; } = string.Empty;
    public int TotalHours { get; init; }
    public int RoomBookingsCount { get; init; }
    public double RoomUtilizationPercentage { get; init; }
    public ImmutableArray<string> TeacherAssignedClasses { get; init; } = ImmutableArray<string>.Empty;
    public ImmutableArray<SubjectTeacherAssignment> ClassAssignments { get; init; } = ImmutableArray<SubjectTeacherAssignment>.Empty;
    public ImmutableArray<RoomBookingSummaryItem> RoomBookings { get; init; } = ImmutableArray<RoomBookingSummaryItem>.Empty;

    internal string Title => FormatTitle(Kind, ResourceHeading);
    internal string RoomUtilizationSummary =>
        $"بيانات استغلال القاعة: نسبة الاستغلال {TotalHours} / 48 ({RoomUtilizationPercentage:F1}%) — الساعات المشغولة: {TotalHours} ساعة — الحجوزات: {RoomBookingsCount} حجز";

    internal string PdfContext(string? context = null) =>
        FormatPdfContext(string.IsNullOrWhiteSpace(context) ? Context : context, HasUnsavedChanges);

    internal string FormatLessonText(TimetablePdfActivity activity)
    {
        var parts = new List<string> { activity.Subject };
        if (Kind == TimetableOutputKind.Class)
        {
            parts.AddRange(activity.ClassSubgroups);
        }
        else
        {
            parts.Add(activity.Groups);
        }

        if (Kind != TimetableOutputKind.Teacher)
        {
            parts.Add(activity.Teacher);
        }

        if (Kind != TimetableOutputKind.Room)
        {
            parts.Add(activity.Room);
        }

        if (activity.Duration > 1)
        {
            parts.Add($"{activity.Duration} س");
        }

        return string.Join(" | ", parts.Where(part => !string.IsNullOrWhiteSpace(part)));
    }

    public static TimetablePdfSnapshot Capture(
        TimetablePrintRequest request,
        DateTimeOffset capturedAt,
        string? context = null)
    {
        ArgumentNullException.ThrowIfNull(request);

        string normalizedContext = string.IsNullOrWhiteSpace(context) ? string.Empty : context;
        List<TimetableActivity> matched = request.Document.Activities
            .Where(activity => Matches(activity, request))
            .ToList();
        string heading = request.Kind switch
        {
            TimetableOutputKind.Teacher =>
                (matched.Select(activity => activity.Teacher).FirstOrDefault(teacher => teacher is not null)
                    ?? request.Document.ResolveTeacher(request.ResourceLabel))
                .GetSafeDisplayName(),
            TimetableOutputKind.Redistribution when string.IsNullOrWhiteSpace(request.ResourceLabel) =>
                RedistributionTitle,
            _ => request.ResourceLabel,
        };
        var clashes = (request.Validation?.Violations ?? []).Where(v => v.Kind is TimetableViolationKind.TeacherOverlap
            or TimetableViolationKind.StudentGroupOverlap or TimetableViolationKind.RoomOverlap).ToArray();
        var activities = matched.Select(a => new TimetablePdfActivity(
            a.Id, (a.Teacher ?? request.Document.ResolveTeacher(a.TeacherKey)).GetSafeDisplayName(), a.Subject.SubjectName,
            FormatGroups(a),
            a.Room.OriginalLabel, a.Span.Day, a.Span.Period, a.Span.StartPeriodIndex, a.Span.Duration,
            clashes.Any(v => v.ActivityId == a.Id || v.ConflictingActivityId == a.Id),
            a.Classes.ToImmutableArray(), a.StudentGroups.Select(g => g.FormattedLabel).ToImmutableArray())
        {
            Subgroups = a.StudentGroups.Select(group => group.Subgroup).OfType<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase).ToImmutableArray(),
        }).ToImmutableArray();
        var rows = request.RedistributionRows.Select(r => new TimetablePdfRedistributionRow(r.FormattedGroup, r.SubjectName,
            r.OriginalTeacherLabel, r.TargetTeacher?.DisplayName ?? r.AssignedTeacherName ?? "—", r.WeeklyPeriodsCount,
            r.TimeChips.ToImmutableArray())).ToImmutableArray();

        var utilization = TimetableGridModel.CalculateRoomUtilization(matched);
        int totalHours = request.Kind == TimetableOutputKind.Teacher
            ? matched.Sum(activity => activity.Span.Duration)
            : utilization.UniqueOccupiedPeriods;
        ImmutableArray<string> teacherAssignedClasses = request.Kind == TimetableOutputKind.Teacher
            ? matched.SelectMany(activity => activity.Classes)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToImmutableArray()
            : ImmutableArray<string>.Empty;
        ImmutableArray<SubjectTeacherAssignment> classAssignments = request.Kind == TimetableOutputKind.Class
            ? TimetableAssignmentRoster.ClassAssignments(matched, request.Document).ToImmutableArray()
            : ImmutableArray<SubjectTeacherAssignment>.Empty;
        ImmutableArray<RoomBookingSummaryItem> roomBookings = request.Kind == TimetableOutputKind.Room
            ? matched.GroupBy(activity => (
                    Class: FormatGroups(activity),
                    Subject: activity.Subject.SubjectName,
                    TeacherKey: activity.TeacherKey))
                .Select(group => new RoomBookingSummaryItem(
                    group.Key.Class,
                    group.Key.Subject,
                    (group.Select(activity => activity.Teacher).FirstOrDefault(teacher => teacher is not null)
                        ?? request.Document.ResolveTeacher(group.Key.TeacherKey))
                    .GetSafeDisplayName(),
                    group.Sum(activity => activity.Span.Duration)))
                .OrderBy(booking => booking.ClassGroup, StringComparer.OrdinalIgnoreCase)
                .ThenBy(booking => booking.Subject, StringComparer.OrdinalIgnoreCase)
                .ThenBy(booking => booking.Teacher, StringComparer.OrdinalIgnoreCase)
                .ToImmutableArray()
            : ImmutableArray<RoomBookingSummaryItem>.Empty;

        int chars = request.SchoolYear.Length + request.CycleCode.Length + heading.Length
            + FormatTitle(request.Kind, heading).Length
            + FormatPdfContext(normalizedContext, request.HasUnsavedChanges).Length
            + activities.Sum(a => a.Id.Length + a.Teacher.Length + a.Subject.Length + a.Groups.Length + a.Room.Length + a.Day.Length
                + a.Classes.Sum(s => s.Length) + a.GroupLabels.Sum(s => s.Length))
            + rows.Sum(r => r.FormattedGroup.Length + r.SubjectName.Length + r.OriginalTeacherLabel.Length + r.TargetTeacher.Length
                + r.TimeChips.Sum(s => s.Length));
        return new TimetablePdfSnapshot(
            request.SchoolYear,
            request.CycleCode,
            request.Kind,
            heading,
            request.HasUnsavedChanges,
            capturedAt,
            activities,
            rows,
            new PdfInputSize(activities.Length + rows.Length, chars),
            request.Branding,
            request.ShowSeal)
        {
            Context = normalizedContext,
            TotalHours = totalHours,
            RoomBookingsCount = utilization.TotalBookings,
            RoomUtilizationPercentage = utilization.UtilizationPercentage,
            TeacherAssignedClasses = teacherAssignedClasses,
            ClassAssignments = classAssignments,
            RoomBookings = roomBookings,
        };
    }

    private static string FormatTitle(TimetableOutputKind kind, string heading) => kind switch
    {
        TimetableOutputKind.Teacher => $"الأستاذ(ة): {heading} — استعمال الزمن الأسبوعي",
        TimetableOutputKind.Class => $"القسم: {heading} — استعمال الزمن الأسبوعي",
        TimetableOutputKind.Room => $"القاعة: {heading} — استعمال الزمن الأسبوعي",
        TimetableOutputKind.Redistribution when heading == RedistributionTitle => heading,
        TimetableOutputKind.Redistribution => $"{heading} — {RedistributionTitle}",
        _ => $"{heading} — استعمال الزمن الأسبوعي",
    };

    private static string FormatPdfContext(string context, bool hasUnsavedChanges)
    {
        if (hasUnsavedChanges)
        {
            return context;
        }

        return string.IsNullOrWhiteSpace(context) ? SavedVersion : $"{context} — {SavedVersion}";
    }

    private static string FormatGroups(TimetableActivity activity) =>
        activity.StudentGroups.Count > 0
            ? string.Join(" + ", activity.StudentGroups.Select(group => group.FormattedLabel))
            : activity.StudentsLabel;

    private static bool Matches(TimetableActivity activity, TimetablePrintRequest request) => request.Kind switch
    {
        TimetableOutputKind.Teacher => string.Equals(activity.TeacherKey, request.ResourceLabel, StringComparison.OrdinalIgnoreCase),
        TimetableOutputKind.Class => activity.StudentGroups.Any(g => g.Overlaps(StudentGroupReference.Parse(request.ResourceLabel))),
        TimetableOutputKind.Room => activity.Room.NormalizedKey == RoomIdentity.NormalizeRoomKey(request.ResourceLabel),
        _ => false,
    };
}
