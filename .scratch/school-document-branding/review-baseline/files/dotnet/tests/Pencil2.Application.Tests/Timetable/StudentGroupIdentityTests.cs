using Pencil2.Application.Timetable;
using Xunit;

namespace Pencil2.Application.Tests.Timetable;

public sealed class StudentGroupIdentityTests
{
    [Fact]
    public void ParsesWholeClassCorrectly()
    {
        StudentGroupReference group = StudentGroupReference.Parse("TCSF-1");
        Assert.Equal("TCSF-1", group.ClassName);
        Assert.Null(group.Subgroup);
        Assert.True(group.IsWholeClass);
        Assert.Equal("TCSF-1", group.FormattedLabel);
        Assert.Equal("TCSF-1", group.OriginalLabel);
    }

    [Theory]
    [InlineData("TCSF-1:G1", "TCSF-1", "G1")]
    [InlineData("TCSF-1:g1", "TCSF-1", "G1")]
    [InlineData("TCSF-2:G2", "TCSF-2", "G2")]
    [InlineData("2BAC-PC-1:G3", "2BAC-PC-1", "G3")]
    public void ParsesSubgroupCorrectly(string input, string expectedClass, string expectedGroup)
    {
        StudentGroupReference group = StudentGroupReference.Parse(input);
        Assert.Equal(expectedClass, group.ClassName);
        Assert.Equal(expectedGroup, group.Subgroup);
        Assert.False(group.IsWholeClass);
        Assert.Equal($"{expectedClass}:{expectedGroup}", group.FormattedLabel);
        Assert.Equal(input, group.OriginalLabel);
    }

    [Theory]
    [InlineData("TCSF-1:G1 + TCSF-2:G2")]
    [InlineData("TCSF-1:G1, TCSF-2:G2")]
    public void ParsesCompoundStudentLabels(string label)
    {
        IReadOnlyList<StudentGroupReference> groups =
            StudentGroupReference.ParseAll(label);

        Assert.Equal(2, groups.Count);
        Assert.Equal("TCSF-1", groups[0].ClassName);
        Assert.Equal("G1", groups[0].Subgroup);
        Assert.Equal("TCSF-2", groups[1].ClassName);
        Assert.Equal("G2", groups[1].Subgroup);
    }

    [Fact]
    [Trait("Category", "Domain")]
    public void SubgroupsOfSameClassCanRunInParallelWithoutOverlap()
    {
        StudentGroupReference g1 = StudentGroupReference.Parse("TCSF-1:G1");
        StudentGroupReference g2 = StudentGroupReference.Parse("TCSF-1:G2");

        // G1 and G2 are disjoint student subsets and can run at the same time
        Assert.False(g1.Overlaps(g2));
        Assert.False(g2.Overlaps(g1));
    }

    [Fact]
    [Trait("Category", "Domain")]
    public void WholeClassOccupiesAllSubgroupsOfThatClass()
    {
        StudentGroupReference wholeClass = StudentGroupReference.Parse("TCSF-1");
        StudentGroupReference g1 = StudentGroupReference.Parse("TCSF-1:G1");
        StudentGroupReference g2 = StudentGroupReference.Parse("TCSF-1:G2");

        Assert.True(wholeClass.Overlaps(g1));
        Assert.True(g1.Overlaps(wholeClass));
        Assert.True(wholeClass.Overlaps(g2));
        Assert.True(g2.Overlaps(wholeClass));
        Assert.True(wholeClass.Overlaps(wholeClass));
    }

    [Fact]
    public void DifferentClassesNeverOverlap()
    {
        StudentGroupReference c1g1 = StudentGroupReference.Parse("TCSF-1:G1");
        StudentGroupReference c2g1 = StudentGroupReference.Parse("TCSF-2:G1");
        StudentGroupReference c2whole = StudentGroupReference.Parse("TCSF-2");

        Assert.False(c1g1.Overlaps(c2g1));
        Assert.False(c1g1.Overlaps(c2whole));
    }

    [Theory]
    [InlineData("TCSF-1:G1 + TCSF-2:G1")]
    [InlineData("TCSF-1:G1, TCSF-2:G1")]
    public void MultiGroupActivityDetectsOverlapPrecisely(string label)
    {
        var span = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 1);
        var subject = new SubjectIdentity("MATH", "الرياضيات");
        var room = RoomIdentity.Create("Salle 1");

        var jointActivity = new TimetableActivity(
            "act-1",
            "tafwij:T1",
            subject,
            label,
            room,
            span);

        var parallelOtherGroup = new TimetableActivity(
            "act-2",
            "tafwij:T2",
            subject,
            "TCSF-1:G2",
            room,
            span);

        var collidingGroup = new TimetableActivity(
            "act-3",
            "tafwij:T3",
            subject,
            "TCSF-1:G1",
            room,
            span);

        var collidingWholeClass = new TimetableActivity(
            "act-4",
            "tafwij:T4",
            subject,
            "TCSF-1",
            room,
            span);

        // G2 does not overlap with G1 of TCSF-1
        Assert.False(jointActivity.OverlapsStudentGroups(parallelOtherGroup));

        // Colliding group shares TCSF-1:G1
        Assert.True(jointActivity.OverlapsStudentGroups(collidingGroup));

        // Whole class TCSF-1 overlaps with joint activity's TCSF-1:G1
        Assert.True(jointActivity.OverlapsStudentGroups(collidingWholeClass));
    }
}
