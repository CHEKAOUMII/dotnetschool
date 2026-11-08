using Pencil2.Application.Staff;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Staff;
using Xunit;

namespace Pencil2.Application.Tests.Staff;

public sealed class AffectedSectionsResolverTests
{
    private static StaffLesson Lesson(
        DayOfWeek day, DayPeriod period, string slot, string section, string subject = "رياضيات") =>
        new(day, period, slot, 0, section, subject, "t1");

    [Fact]
    public void DayNameIsSundayFirstArabic()
    {
        Assert.Equal("الأحد", AffectedSectionsResolver.DayName(DayOfWeek.Sunday));
        Assert.Equal("الاثنين", AffectedSectionsResolver.DayName(DayOfWeek.Monday));
        Assert.Equal("السبت", AffectedSectionsResolver.DayName(DayOfWeek.Saturday));
        Assert.Equal(7, AffectedSectionsResolver.DayNames.Count);
    }

    [Fact]
    public void SectionsAreNormalizedDedupedAndSorted()
    {
        var lessons = new[]
        {
            Lesson(DayOfWeek.Monday, DayPeriod.Morning, "H2", "TC-2:G1"),
            Lesson(DayOfWeek.Monday, DayPeriod.Morning, "H1", "TC-1:G1"),
            Lesson(DayOfWeek.Monday, DayPeriod.Morning, "H3", "TC-1:g2"),
            Lesson(DayOfWeek.Monday, DayPeriod.Morning, "H4", "  "),
            Lesson(DayOfWeek.Monday, DayPeriod.Morning, "H4", "TC-3", subject: "  "),
            Lesson(DayOfWeek.Tuesday, DayPeriod.Morning, "H1", "TC-9"),
        };

        var sections = AffectedSectionsResolver.GetSectionsForDay(lessons, DayOfWeek.Monday, AbsencePeriod.FullDay);

        Assert.Equal(["TC-1", "TC-2"], sections);
    }

    [Fact]
    public void PeriodFilterSelectsHalfDay()
    {
        var lessons = new[]
        {
            Lesson(DayOfWeek.Monday, DayPeriod.Morning, "H1", "TC-1"),
            Lesson(DayOfWeek.Monday, DayPeriod.Afternoon, "H1", "TC-2"),
        };

        Assert.Equal(
            ["TC-1"],
            AffectedSectionsResolver.GetSectionsForDay(lessons, DayOfWeek.Monday, AbsencePeriod.Morning));
        Assert.Equal(
            ["TC-1", "TC-2"],
            AffectedSectionsResolver.GetSectionsForDay(lessons, DayOfWeek.Monday, AbsencePeriod.FullDay));
        Assert.True(AffectedSectionsResolver.MatchesPeriod(DayPeriod.Afternoon, AbsencePeriod.FullDay));
        Assert.False(AffectedSectionsResolver.MatchesPeriod(DayPeriod.Afternoon, AbsencePeriod.Morning));
    }

    [Fact]
    public void ScheduleMergesConsecutiveSameSectionSlots()
    {
        var lessons = new[]
        {
            Lesson(DayOfWeek.Monday, DayPeriod.Morning, "H1", "TC-1:G1"),
            Lesson(DayOfWeek.Monday, DayPeriod.Morning, "H2", "TC-1:G2"),
            Lesson(DayOfWeek.Monday, DayPeriod.Morning, "H2", "TC-1:G1"),
            Lesson(DayOfWeek.Monday, DayPeriod.Afternoon, "H1", "TC-2"),
        };

        var schedule = AffectedSectionsResolver.GetScheduleForDay(lessons, DayOfWeek.Monday, AbsencePeriod.Morning);

        Assert.Equal(["08:30-10:30"], schedule);
    }

    [Fact]
    public void ScheduleKeepsDifferentSectionsSeparate()
    {
        var lessons = new[]
        {
            Lesson(DayOfWeek.Monday, DayPeriod.Morning, "H1", "TC-1"),
            Lesson(DayOfWeek.Monday, DayPeriod.Morning, "H2", "TC-2"),
        };

        var schedule = AffectedSectionsResolver.GetScheduleForDay(lessons, DayOfWeek.Monday, AbsencePeriod.FullDay);

        Assert.Equal(["08:30-09:30", "09:30-10:30"], schedule);
    }

    [Fact]
    public void SchedulableDatesKeepOnlyDaysWithLessonsInPeriod()
    {
        var lessons = new[]
        {
            Lesson(DayOfWeek.Monday, DayPeriod.Morning, "H1", "TC-1"),
        };
        var monday = new DateOnly(2026, 10, 5);
        var sunday = new DateOnly(2026, 10, 11);

        SchedulableRange range = AffectedSectionsResolver.SelectSchedulableDates(
            lessons, monday, sunday, AbsencePeriod.Morning);

        Assert.Equal(new[] { monday }, range.Dates);
        Assert.Equal(6, range.SkippedCount);
        Assert.True(range.FilteredByTimetable);
    }

    [Fact]
    public void SchedulableDatesKeepEveryDateWithoutTimetableData()
    {
        var from = new DateOnly(2026, 10, 5);
        var to = new DateOnly(2026, 10, 7);

        SchedulableRange range = AffectedSectionsResolver.SelectSchedulableDates(
            Array.Empty<StaffLesson>(), from, to, AbsencePeriod.FullDay);

        Assert.Equal(new[] { from, from.AddDays(1), to }, range.Dates);
        Assert.Equal(0, range.SkippedCount);
        Assert.False(range.FilteredByTimetable);
    }

    [Fact]
    public void SchedulableDatesNormalizeReversedRange()
    {
        var from = new DateOnly(2026, 10, 7);

        SchedulableRange range = AffectedSectionsResolver.SelectSchedulableDates(
            Array.Empty<StaffLesson>(), from, from.AddDays(-2), AbsencePeriod.FullDay);

        Assert.Equal(new[] { from }, range.Dates);
    }

    [Fact]
    public async Task NullReaderReportsNoTimetableData()
    {
        Assert.False(await NullStaffTimetableReader.Instance.HasTimetableDataAsync(
            "2025/2026", "secondary_collegial"));
        Assert.Empty(await NullStaffTimetableReader.Instance.GetTeacherLessonsAsync(
            7, "أحمد", "2025/2026", "secondary_collegial"));
    }

    [Fact]
    public void ParitySettingsDefaultToPreserve()
    {
        Assert.False(new CompensationOptions().HonorAbsencePeriod);
        Assert.False(new DailyReportOptions().DedupeSessions);
    }
}
