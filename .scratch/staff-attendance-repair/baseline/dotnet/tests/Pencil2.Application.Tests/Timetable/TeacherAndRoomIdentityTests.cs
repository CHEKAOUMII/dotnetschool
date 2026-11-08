using Pencil2.Application.Timetable;
using Xunit;

namespace Pencil2.Application.Tests.Timetable;

public sealed class TeacherAndRoomIdentityTests
{
    [Fact]
    public void SafeDisplayNameNeverShowsRawStorageKeyWhenAlternativeExists()
    {
        var teacherWithCanonical = new TeacherIdentity(
            teacherKey: "tafwij:ALAMI",
            teacherId: 10,
            displayName: "dbteacher:10",
            teacherName: "محمد العلمي",
            sourceName: "ALAMI");

        Assert.Equal("محمد العلمي", teacherWithCanonical.GetSafeDisplayName());

        var teacherWithSource = new TeacherIdentity(
            teacherKey: "tafwij:IDRISSI",
            teacherId: null,
            displayName: "tafwij:IDRISSI",
            teacherName: null,
            sourceName: "IDRISSI",
            sourceDisplayName: "ليلى الإدريسي");

        Assert.Equal("ليلى الإدريسي", teacherWithSource.GetSafeDisplayName());
    }

    [Fact]
    public void SafeDisplayNameCleansUpStorageKeyPrefixWhenNoOtherNameExists()
    {
        var teacher = new TeacherIdentity(
            teacherKey: "tafwij:FATIMA_ZAHRA",
            teacherId: null,
            displayName: "tafwij:FATIMA_ZAHRA");

        Assert.Equal("FATIMA ZAHRA", teacher.GetSafeDisplayName());

        var dbTeacher = new TeacherIdentity(
            teacherKey: "dbteacher:42",
            teacherId: 42,
            displayName: "dbteacher:42");

        Assert.Equal("أستاذ 42", dbTeacher.GetSafeDisplayName());
    }

    [Fact]
    public void UnresolvedTeacherRetainsExplicitStatus()
    {
        var unresolved = new TeacherIdentity(
            teacherKey: "tafwij:NEW_PROF",
            teacherId: null,
            displayName: "أستاذ جديد",
            matchStatus: "unmatched");

        Assert.False(unresolved.IsResolved);
        Assert.Null(unresolved.TeacherId);
        Assert.Equal("unmatched", unresolved.MatchStatus);
    }

    [Theory]
    [InlineData("Salle 1", "salle 1")]
    [InlineData("  Salle   1  ", "salle 1")]
    [InlineData("LAB-INFO / 02", "lab-info / 02")]
    [InlineData("قاعة 5", "قاعة 5")]
    [InlineData("Room A & B", "room a & b")]
    public void RoomNormalizationIsConservativeAndPreservesSpecialCharacters(
        string rawLabel,
        string expectedNormalized)
    {
        var room = RoomIdentity.Create(rawLabel);
        Assert.Equal(rawLabel, room.OriginalLabel);
        Assert.Equal(expectedNormalized, room.NormalizedKey);
        Assert.False(room.IsEmpty);
    }

    [Fact]
    public void EmptyAndNullRoomsDoNotCollide()
    {
        var emptyRoom1 = RoomIdentity.Create("");
        var emptyRoom2 = RoomIdentity.Create("   ");
        var nullRoom = RoomIdentity.Create(null);

        Assert.True(emptyRoom1.IsEmpty);
        Assert.True(emptyRoom2.IsEmpty);
        Assert.True(nullRoom.IsEmpty);

        Assert.False(emptyRoom1.Matches(emptyRoom2));
        Assert.False(emptyRoom1.Matches(nullRoom));
    }

    [Fact]
    public void RoomsWithSameConservativeNormalizedKeyMatch()
    {
        var roomA = RoomIdentity.Create("Salle 1");
        var roomB = RoomIdentity.Create("  salle   1 ");
        var roomC = RoomIdentity.Create("Salle 2");

        Assert.True(roomA.Matches(roomB));
        Assert.True(roomB.Matches(roomA));
        Assert.False(roomA.Matches(roomC));
    }
}
