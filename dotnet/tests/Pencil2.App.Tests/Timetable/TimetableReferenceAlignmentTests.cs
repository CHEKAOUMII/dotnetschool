using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows.Documents;
using Pencil2.App.Timetable;
using Pencil2.App.Timetable.Output;
using Pencil2.Application.Timetable;
using Xunit;

namespace Pencil2.App.Tests.Timetable;

public sealed class TimetableReferenceAlignmentTests
{
    // ==========================================
    // Phase A: Conflict & Notice Presentation
    // ==========================================

    [Fact]
    public void PhaseAMappingNoticesDoNotInflateClashCount()
    {
        // Document with only an unresolved identity notice
        var document = new TimetableDocument();
        var validationResult = new TimetableValidationResult(
            violations:
            [
                new TimetableViolation(
                    TimetableViolationKind.UnresolvedIdentity,
                    ViolationSeverity.Warning,
                    "Unresolved teacher identity",
                    teacherKey: "placeholder_123"),
            ],
            diagnostics:
            [
                TimetableValidationDiagnostic.IncompleteCheck("UNRESOLVED_IDENTITY", "Notice", teacherKey: "placeholder_123"),
            ]);

        var report = TimetableIssueReport.Build(validationResult, document, TimetableTab.Teachers, "placeholder_123");

        Assert.Equal(0, report.SchoolClashCount);
        Assert.False(report.HasSchoolClashes);
        Assert.Equal(2, report.SchoolNoticeCount);
        Assert.Contains("\u0644\u0627 \u062a\u0648\u062c\u062f \u062a\u0639\u0627\u0631\u0636\u0627\u062a", report.SchoolClashSummaryText);
    }

    [Fact]
    public void PhaseARealSchedulingOverlapsAreCountedAsClashes()
    {
        var document = new TimetableDocument();
        var validationResult = new TimetableValidationResult(
            violations:
            [
                new TimetableViolation(
                    TimetableViolationKind.TeacherOverlap,
                    ViolationSeverity.Blocking,
                    "Teacher double-booked",
                    day: TimetableDays.Monday,
                    period: DayPeriod.Morning,
                    slotKey: "H1",
                    teacherKey: "T1",
                    activityId: "act1",
                    conflictingActivityId: "act2"),
                new TimetableViolation(
                    TimetableViolationKind.RoomOverlap,
                    ViolationSeverity.Blocking,
                    "Room double-booked",
                    day: TimetableDays.Monday,
                    period: DayPeriod.Morning,
                    slotKey: "H1",
                    room: "Salle 1",
                    activityId: "act1",
                    conflictingActivityId: "act2"),
            ],
            diagnostics: []);

        var report = TimetableIssueReport.Build(validationResult, document, TimetableTab.Teachers, "T1");

        Assert.Equal(2, report.SchoolClashCount);
        Assert.True(report.HasSchoolClashes);
        Assert.Contains("2", report.SchoolClashSummaryText);
    }

    [Theory]
    [InlineData(TimetableTab.Teachers, " t2 ", 1)]
    [InlineData(TimetableTab.Students, "1AM1", 1)]
    [InlineData(TimetableTab.Students, "1AM1:g1", 1)]
    [InlineData(TimetableTab.Students, "1AM1:G2", 0)]
    [InlineData(TimetableTab.Rooms, " salle   1 ", 1)]
    [InlineData(TimetableTab.Rooms, "Salle 2", 0)]
    [InlineData(TimetableTab.Rooms, " ", 0)]
    public void SelectedResourceUsesFirstMatchingActivityAndPreservesIssueOrder(
        TimetableTab tab, string key, int expectedClashes)
    {
        var span = new TimetableSpan(TimetableDays.Monday, DayPeriod.Morning, "H1", 1);
        var subject = new SubjectIdentity("MATH", "Math");
        var first = new TimetableActivity("a", "T2", subject, "1AM1:G1", new RoomIdentity("Salle 1"), span);
        var duplicate = new TimetableActivity("a", "T3", subject, "1AM1:G2", new RoomIdentity("Salle 2"), span);
        var document = new TimetableDocument { Activities = [first, duplicate] };
        var validation = new TimetableValidationResult(
            [
                new TimetableViolation(TimetableViolationKind.TeacherOverlap, ViolationSeverity.Blocking,
                    "Overlap", activityId: "other", conflictingActivityId: "a"),
                new TimetableViolation(TimetableViolationKind.DurationOverflow, ViolationSeverity.Blocking,
                    "Overflow", activityId: "a"),
            ],
            [TimetableValidationDiagnostic.IncompleteCheck("MISSING", "Notice", teacherKey: "unrelated")]);

        var report = TimetableIssueReport.Build(validation, document, tab, key);

        Assert.Equal((1, 1, 1), (report.SchoolClashCount, report.SchoolRuleFailureCount, report.SchoolNoticeCount));
        Assert.Equal(expectedClashes, report.SelectedResourceClashCount);
        Assert.Equal(expectedClashes, report.SelectedResourceRuleFailureCount);
        Assert.Equal(0, report.SelectedResourceNoticeCount);
        Assert.Equal(report.AllSchoolIssues.Take(expectedClashes * 2), report.SelectedResourceIssues);
    }

    [Fact]
    public void PhaseARoomClashDetectionChecksActualOverlaps()
    {
        var act1 = new TimetableActivity("a1", "T1", new SubjectIdentity("MATH", "Math"), "1AM1", new RoomIdentity("Salle 1"),
            new TimetableSpan(TimetableDays.Monday, DayPeriod.Morning, "H1", 1));
        var act2 = new TimetableActivity("a2", "T2", new SubjectIdentity("FRAN", "Francais"), "1AM2", new RoomIdentity("Salle 1"),
            new TimetableSpan(TimetableDays.Monday, DayPeriod.Morning, "H2", 1));

        // Different times: no overlap clash
        var validationEmpty = new TimetableValidationResult([], []);
        bool hasConflictDisjoint = TimetableIssueReport.HasRoomOverlapClash(validationEmpty, "Salle 1", [act1, act2]);
        Assert.False(hasConflictDisjoint);

        // Same time: overlap clash detected
        var act3 = new TimetableActivity("a3", "T3", new SubjectIdentity("ARAB", "Arabe"), "1AM3", new RoomIdentity("Salle 1"),
            new TimetableSpan(TimetableDays.Monday, DayPeriod.Morning, "H1", 1));
        bool hasConflictOverlapping = TimetableIssueReport.HasRoomOverlapClash(validationEmpty, "Salle 1", [act1, act3]);
        Assert.True(hasConflictOverlapping);
    }

    // ==========================================
    // Phase B: Grid Layout, Multi-Period & Tracks
    // ==========================================

    [Fact]
    public void PhaseBGridColumnsMapMorningAndAfternoonWithMiddayBreak()
    {
        // Morning slots 1..4 map to columns 1..4
        Assert.Equal(1, TimetableGridModel.PeriodToGridColumn(DayPeriod.Morning, 1));
        Assert.Equal(2, TimetableGridModel.PeriodToGridColumn(DayPeriod.Morning, 2));
        Assert.Equal(3, TimetableGridModel.PeriodToGridColumn(DayPeriod.Morning, 3));
        Assert.Equal(4, TimetableGridModel.PeriodToGridColumn(DayPeriod.Morning, 4));

        // Afternoon slots 1..4 map to columns 6..9 (leaving column 5 for midday separator)
        Assert.Equal(6, TimetableGridModel.PeriodToGridColumn(DayPeriod.Afternoon, 1));
        Assert.Equal(7, TimetableGridModel.PeriodToGridColumn(DayPeriod.Afternoon, 2));
        Assert.Equal(8, TimetableGridModel.PeriodToGridColumn(DayPeriod.Afternoon, 3));
        Assert.Equal(9, TimetableGridModel.PeriodToGridColumn(DayPeriod.Afternoon, 4));
    }

    [Fact]
    public void GridLabelsAndLegendsReflectTheSelectedResource()
    {
        var document = new TimetableDocument();
        var activity = new TimetableActivity("a", "T1", new("MATH", "Math"), "1AM1", new("Lab"),
            new(TimetableDays.Monday, DayPeriod.Afternoon, "H2", 2), new("T1", 1, "Sara"));

        var teacher = TimetableGridModel.FromTeacher([activity], document);
        var room = TimetableGridModel.FromRoom([activity], document);
        var section = TimetableGridModel.FromClass([activity], document);

        Assert.Equal("Math، 1AM1، Lab، 2 س", Assert.Single(teacher.Cells).AccessibleName);
        Assert.Equal("Math، 1AM1، Sara، 2 س", Assert.Single(room.Cells).AccessibleName);
        Assert.Equal("Math، Sara، Lab", Assert.Single(section.Cells).AccessibleName);
        Assert.Equal("Math", room.Cells[0].HeaderSecondaryText);
        Assert.Equal("Sara", section.Cells[0].BodyText);
        Assert.Equal("1AM1", teacher.Cells[0].HeaderPrimaryText);
        Assert.Equal(Assert.Single(teacher.LegendItems), Assert.Single(room.LegendItems));
        Assert.Equal("MATH", Assert.Single(section.LegendItems).SubjectName);
        Assert.Equal(TimetableCategoryPalette.GetSubjectColor("MATH").BackgroundKey, section.Cells[0].BackgroundResourceKey);
    }

    [Fact]
    public void ParallelLessonsKeepIndividualWarningsAndFlagTheWholeCell()
    {
        var span = new TimetableSpan(TimetableDays.Monday, DayPeriod.Morning, "H1", 1);
        var first = new TimetableActivity("a", "T1", new("MATH", "Math"), "1AM1:G1", new("Lab"), span);
        var second = new TimetableActivity("b", "T2", new("FR", "French"), "1AM1:G2", new("R2"), span);
        var validation = new TimetableValidationResult([
            new(TimetableViolationKind.RoomOverlap, ViolationSeverity.Blocking, "", conflictingActivityId: "B"),
            new(TimetableViolationKind.MissingRequiredValue, ViolationSeverity.Warning, "", activityId: "A"),
        ]);

        var grid = TimetableGridModel.FromClass([first, second], new(), validation);
        var cell = Assert.Single(grid.Cells);

        Assert.True(cell.HasConflict);
        Assert.True(cell.HasNotice);
        Assert.False(cell.Lessons[0].HasConflict);
        Assert.True(cell.Lessons[0].HasNotice);
        Assert.True(cell.Lessons[1].HasConflict);
        Assert.False(cell.Lessons[1].HasNotice);
        Assert.Equal(TimetableCategoryPalette.NeutralBackgroundKey, cell.BackgroundResourceKey);
        Assert.Equal("Math / French", cell.BodyText);
        Assert.Equal((1, 2, 2, 2), TimetableGridModel.CalculateStudentStats([first, second]));
    }

    [Fact]
    public void PhaseBMultiPeriodLessonGetsContiguousColumnSpan()
    {
        var doc = new TimetableDocument();
        var act = new TimetableActivity(
            "act1",
            "T1",
            new SubjectIdentity("MATH", "Math"),
            "1AM1",
            new RoomIdentity("Salle 1"),
            new TimetableSpan(TimetableDays.Tuesday, DayPeriod.Morning, "H1", 2)); // Duration = 2

        var model = TimetableGridModel.FromTeacher([act], doc);

        Assert.Single(model.Cells);
        var cell = model.Cells[0];
        Assert.Equal(2, cell.GridRow); // Tuesday = Row 2
        Assert.Equal(1, cell.GridColumn); // Morning H1 = Col 1
        Assert.Equal(2, cell.ColumnSpan); // Span across 2 periods (08:30-10:30)
        Assert.Equal("2 \u0633", cell.DurationBadgeText);
    }

    [Fact]
    public void PhaseBParallelDisjointSubgroupsAreClusteredInSplitLayout()
    {
        var doc = new TimetableDocument();
        var actG1 = new TimetableActivity(
            "act1",
            "T1",
            new SubjectIdentity("FRAN", "Francais"),
            "1AM1:G1",
            new RoomIdentity("Salle 1"),
            new TimetableSpan(TimetableDays.Monday, DayPeriod.Morning, "H3", 1));

        var actG2 = new TimetableActivity(
            "act2",
            "T2",
            new SubjectIdentity("INFO", "Informatique"),
            "1AM1:G2",
            new RoomIdentity("Salle 2"),
            new TimetableSpan(TimetableDays.Monday, DayPeriod.Morning, "H3", 1));

        var model = TimetableGridModel.FromClass([actG1, actG2], doc);

        Assert.Single(model.Cells);
        var cell = model.Cells[0];
        Assert.True(cell.IsSplitGroup);
        Assert.Equal(2, cell.Lessons.Count);
        Assert.Equal(3, cell.GridColumn); // Morning H3 = Col 3
    }

    [Fact]
    public void PhaseBUnequalDurationSimultaneousLessonsAllocateDistinctTracksWithoutStretching()
    {
        var doc = new TimetableDocument();
        // 1-hour lesson and 2-hour lesson overlapping in Morning H1
        var act1h = new TimetableActivity(
            "act1",
            "T1",
            new SubjectIdentity("PHYS", "Physique"),
            "1AM1",
            new RoomIdentity("Lab 1"),
            new TimetableSpan(TimetableDays.Wednesday, DayPeriod.Morning, "H1", 1));

        var act2h = new TimetableActivity(
            "act2",
            "T1",
            new SubjectIdentity("SCIE", "Sciences"),
            "1AM2",
            new RoomIdentity("Lab 2"),
            new TimetableSpan(TimetableDays.Wednesday, DayPeriod.Morning, "H1", 2));

        var model = TimetableGridModel.FromTeacher([act1h, act2h], doc);

        Assert.Equal(2, model.Cells.Count);

        var cell1h = model.Cells.First(c => c.ColumnSpan == 1);
        var cell2h = model.Cells.First(c => c.ColumnSpan == 2);

        // Durations are preserved: 1h is 1 col, 2h is 2 cols
        Assert.Equal(1, cell1h.ColumnSpan);
        Assert.Equal(2, cell2h.ColumnSpan);

        // Distinct vertical tracks with guaranteed non-overlapping bounds
        Assert.NotNull(cell1h.CellHeight);
        Assert.NotNull(cell2h.CellHeight);
        Assert.True(cell1h.CellHeight >= 50, "Track height must be sufficient for readable card typography.");
        double separation = Math.Abs(cell1h.CellMargin.Top - cell2h.CellMargin.Top);
        Assert.True(separation >= cell1h.CellHeight, "Track separation must prevent overlapping card geometry.");
    }

    [Fact]
    public void PhaseBCategoryColorsAssignReadablePalette()
    {
        var arabColor = TimetableCategoryPalette.GetColor("\u0627\u0644\u0644\u063a\u0629 \u0627\u0644\u0639\u0631\u0628\u064a\u0629");
        var mathColor = TimetableCategoryPalette.GetColor("\u0631\u064a\u0627\u0636\u064a\u0627\u062a");
        var frColor = TimetableCategoryPalette.GetColor("francais");
        var sciColor = TimetableCategoryPalette.GetColor("sciences");

        Assert.StartsWith("Pencil.Timetable.", arabColor.BackgroundKey, StringComparison.Ordinal);
        Assert.StartsWith("Pencil.Timetable.", mathColor.BackgroundKey, StringComparison.Ordinal);
        Assert.NotEqual(arabColor.BackgroundKey, mathColor.BackgroundKey);
        Assert.NotEqual(frColor.BackgroundKey, sciColor.BackgroundKey);
    }

    // ==========================================
    // Phase E: Print Document Builder
    // ==========================================

    [Fact]
    public void PhaseESelectedResourceA4LandscapePrintingMatchesReference()
    {
        RunSta(() =>
        {
            var act1 = new TimetableActivity(
                "act1",
                "T1",
                new SubjectIdentity("MATH", "Math"),
                "1AM1",
                new RoomIdentity("Salle 1"),
                new TimetableSpan(TimetableDays.Monday, DayPeriod.Morning, "H1", 2));

            var doc = new TimetableDocument
            {
                Activities = [act1],
            };

            var request = new TimetablePrintRequest(
                "2026/2027",
                "School 1",
                true,
                TimetableOutputKind.Teacher,
                "T1",
                doc,
                []);

            var flowDoc = TimetablePrintDocumentBuilder.BuildDocument(request);

            Assert.NotNull(flowDoc);
            // Landscape check: PageWidth > PageHeight
            Assert.True(flowDoc.PageWidth > flowDoc.PageHeight);

            string text = new TextRange(flowDoc.ContentStart, flowDoc.ContentEnd).Text;
            Assert.Contains("2026/2027", text);
            Assert.Contains("1AM1", text);
            Assert.Contains("Salle 1", text);
            Assert.Contains("Math", text);
            Assert.Contains(TimetableDays.Monday, text); // Monday header from TimetableDays
            Assert.Contains("\u0627\u0633\u062a\u0639\u0645\u0627\u0644 \u0627\u0644\u0632\u0645\u0646", text); // Timetable heading in Arabic
        });
    }

    private static void RunSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }
}
