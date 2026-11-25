using Pencil2.App.Timetable.Output;
using Pencil2.Application.Timetable;
using Xunit;

namespace Pencil2.App.Tests.Timetable;

public sealed class TimetablePdfSnapshotTests
{
    [Theory]
    [InlineData(TimetableOutputKind.Teacher, "t1")]
    [InlineData(TimetableOutputKind.Class, "Class:G1")]
    [InlineData(TimetableOutputKind.Room, " Room 1 ")]
    public void CapturesOnlySelectedResource(TimetableOutputKind kind, string resource)
    {
        var document = new TimetableDocument { Activities = [Lesson("a", "T1", "Class:G1", "Room 1"), Lesson("b", "T2", "Other", "Room 2")] };
        var snapshot = TimetablePdfSnapshot.Capture(new("year", "cycle", true, kind, resource, document, []), DateTimeOffset.UnixEpoch);
        var activity = Assert.Single(snapshot.Activities);
        Assert.Equal("a", activity.Id);
        Assert.Equal("Class", Assert.Single(activity.Classes));
        Assert.Equal(1, activity.StartPeriodIndex);
        Assert.True(snapshot.HasUnsavedChanges);
    }

    [Fact]
    public void CaptureCopiesRowsAndActivitiesAndMarksBothSidesOfClash()
    {
        var chips = new List<string> { "Monday" };
        var rows = new List<TimetableRedistributionRow> { new() { ClassName = "Class", SubjectName = "Math", TargetTeacher = new(null, "T2", "Selected", null, false), TimeChips = chips } };
        var document = new TimetableDocument { Activities = [Lesson("a", "T1", "Class", "Room"), Lesson("b", "T1", "Class", "Room")] };
        var validation = new TimetableValidationResult([new(TimetableViolationKind.RoomOverlap, ViolationSeverity.Blocking, "clash", activityId: "a", conflictingActivityId: "b")]);
        var snapshot = TimetablePdfSnapshot.Capture(new TimetablePrintRequest("year", "cycle", false, TimetableOutputKind.Teacher, "T1", document, rows) { Validation = validation }, DateTimeOffset.UnixEpoch);
        document.Activities = [];
        rows.Clear();
        chips[0] = "changed";
        Assert.Equal(2, snapshot.Activities.Length);
        Assert.All(snapshot.Activities, a => Assert.True(a.HasClash));
        var row = Assert.Single(snapshot.RedistributionRows);
        Assert.Equal("Selected", row.TargetTeacher);
        Assert.Equal("Monday", Assert.Single(row.TimeChips));
        Assert.Equal(3, snapshot.InputSize.Items);
    }

    [Fact]
    public void EmptySelectionIsValid()
    {
        var snapshot = TimetablePdfSnapshot.Capture(new("year", "cycle", false, TimetableOutputKind.Room, "none", new TimetableDocument(), []), DateTimeOffset.UnixEpoch);
        Assert.Empty(snapshot.Activities);
        Assert.Empty(snapshot.RedistributionRows);
        Assert.Equal(0, snapshot.InputSize.Items);
    }

    private static TimetableActivity Lesson(string id, string teacher, string students, string room) =>
        new(id, teacher, new SubjectIdentity(null, "Math"), students, new RoomIdentity(room), new TimetableSpan("الاثنين", DayPeriod.Morning, "H1", 1));
}
