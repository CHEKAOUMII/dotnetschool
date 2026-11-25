using System.Collections.Immutable;
using Pencil2.App.Timetable.Output;
using Pencil2.Application.Timetable;
using Xunit;

namespace Pencil2.App.Tests.Timetable;

public sealed class TimetablePdfDocumentTests
{
    [Fact]
    public void TracksPreserveOverlappingAndAdjacentActivities()
    {
        var activities = new[] { Lesson("a", 1, 2), Lesson("b", 2, 2), Lesson("c", 3, 1) };
        var tracks = TimetablePdfDocument.AssignTracks(activities);
        Assert.Equal(2, tracks.Count);
        Assert.Equal(2, tracks[0].Count);
        Assert.Equal("a", tracks[0][0].Id);
        Assert.Equal("c", tracks[0][1].Id);
        Assert.Equal("b", Assert.Single(tracks[1]).Id);
        Assert.Equal(activities.Length, tracks.Sum(t => t.Count));
    }

    [Fact]
    public void EmptyActivitiesHaveNoTracks() => Assert.Empty(TimetablePdfDocument.AssignTracks([]));

    private static TimetablePdfActivity Lesson(string id, int start, int duration) =>
        new(id, "teacher", "subject", "group", "room", TimetableDays.Monday, DayPeriod.Morning, start, duration, false, ImmutableArray<string>.Empty, ImmutableArray<string>.Empty);
}

