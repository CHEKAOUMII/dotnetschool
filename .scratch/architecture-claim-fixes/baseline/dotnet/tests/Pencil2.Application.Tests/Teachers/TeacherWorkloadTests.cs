using Pencil2.Application.Teachers;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Teachers;
using Xunit;

namespace Pencil2.Application.Tests.Teachers;

public sealed class TeacherWorkloadTests
{
    private static TeacherLessonRow Lesson(
        int day, DayPeriod period, int slot, string section, string? activity)
        => new((DayOfWeek)day, TimetableDays.FromDayOfWeek((DayOfWeek)day), period, $"H{slot}", slot,
            section, "الرياضيات", "قاعة 1", activity, "secondary_collegial");

    [Fact]
    public void JointGroupsAndDuplicateRowsCountOneWeeklyPeriod()
    {
        TeacherLessonRow[] lessons =
        [
            Lesson(1, DayPeriod.Morning, 1, "2APIC-1", "joint-1"),
            Lesson(1, DayPeriod.Morning, 1, "2APIC-2", "joint-1"),
            Lesson(1, DayPeriod.Morning, 2, "2APIC-1", "single-2"),
        ];

        TeacherWorkloadSummary summary = TeacherWorkloadCalculator.Calculate(24, lessons, null, null);

        Assert.Equal(2, summary.TeachingHours);
        Assert.Equal(2, summary.PlannedTotal);
        Assert.Equal(22, summary.Remaining);
        Assert.Equal(0, summary.Excess);
        Assert.Null(summary.SupportHours);
        Assert.Null(summary.ActivityHours);
        Assert.True(summary.HasUnrecordedManual);
    }
    [Fact]
    public void ZeroManualHoursAreRecordedAndStayDistinctFromBlank()
    {
        TeacherWorkloadSummary summary = TeacherWorkloadCalculator.Calculate(
            24, [Lesson(1, DayPeriod.Morning, 1, "2APIC-1", "a")], 0, 0);

        Assert.Equal(0, summary.SupportHours);
        Assert.Equal(0, summary.ActivityHours);
        Assert.False(summary.HasUnrecordedManual);
        Assert.Equal(1, summary.PlannedTotal);
        Assert.Equal(23, summary.Remaining);
    }

    [Fact]
    public void ExcessIsNumericOnlyAndDoesNotClaimCompensation()
    {
        TeacherWorkloadSummary summary = TeacherWorkloadCalculator.Calculate(
            21,
            [Lesson(1, DayPeriod.Morning, 1, "A", "a"), Lesson(1, DayPeriod.Morning, 2, "A", "b")],
            18.5, 1.5);

        Assert.Equal(2, summary.TeachingHours);
        Assert.Equal(22, summary.PlannedTotal);
        Assert.Equal(0, summary.Remaining);
        Assert.Equal(1, summary.Excess);
        Assert.False(summary.HasUnrecordedManual);
    }

    [Theory]
    [InlineData("secondary_collegial", 24)]
    [InlineData("secondary_qualifiant", 21)]
    public void ReferenceWorkloadFollowsSelectedCycle(string cycle, int expected) =>
        Assert.Equal(expected, TeacherWorkloadReference.ForCycle(cycle));

    [Fact]
    public void UnknownCycleHasNoInventedReference() =>
        Assert.Null(TeacherWorkloadReference.ForCycle("primary"));
}