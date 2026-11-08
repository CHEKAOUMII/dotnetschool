using Pencil2.Application.Timetable;
using Xunit;

namespace Pencil2.Application.Tests.Timetable;

public sealed class JointActivityAndMultiplicityTests
{
    [Fact]
    public void ProvenJointActivitiesArePreservedWhenIndicatedBySourceActivityId()
    {
        var span = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 2);
        var subject = new SubjectIdentity("MATH", "الرياضيات");
        var room = RoomIdentity.Create("Amphi");

        // Two activities with the same source activity ID "101" (e.g. co-teaching or merged class)
        var act1 = new TimetableActivity(
            "act-1",
            "tafwij:T1",
            subject,
            "TCSF-1:G1",
            room,
            span,
            sourceMetadata: ActivitySourceMetadata.FromFet("101", tag: "joint"));

        var act2 = new TimetableActivity(
            "act-2",
            "tafwij:T2",
            subject,
            "TCSF-1:G2",
            room,
            span,
            sourceMetadata: ActivitySourceMetadata.FromFet("101", tag: "joint"));

        Assert.True(act1.IsSameJointActivity(act2));
        Assert.True(act2.IsSameJointActivity(act1));
    }

    [Fact]
    public void JointActivityIsNotInferredFromAdjacentSameLabelsAlone()
    {
        var span = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 1);
        var subject = new SubjectIdentity("MATH", "الرياضيات");
        var room = RoomIdentity.Create("Salle 1");

        // Two activities with identical subject and class labels, but DIFFERENT source activity IDs
        var act1 = new TimetableActivity(
            "act-1",
            "tafwij:T1",
            subject,
            "TCSF-1",
            room,
            span,
            sourceMetadata: ActivitySourceMetadata.FromFet("101"));

        var act2 = new TimetableActivity(
            "act-2",
            "tafwij:T1",
            subject,
            "TCSF-1",
            room,
            span,
            sourceMetadata: ActivitySourceMetadata.FromFet("102"));

        Assert.False(act1.IsSameJointActivity(act2));

        // Two activities with NO source activity IDs (e.g. manual entries with same label)
        var manual1 = new TimetableActivity("m-1", "tafwij:T1", subject, "TCSF-1", room, span);
        var manual2 = new TimetableActivity("m-2", "tafwij:T1", subject, "TCSF-1", room, span);

        Assert.False(manual1.IsSameJointActivity(manual2));
    }

    [Fact]
    public void SlotMultiplicityPreservesSimultaneousDistinctLessonsWithoutOverwriting()
    {
        var span = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 1);
        var subject = new SubjectIdentity("PHYSICS_CHEMISTRY", "الفيزياء");

        // Teacher T1 has two distinct parallel group lessons at the same slot
        var group1Lesson = new TimetableActivity(
            "act-g1",
            "tafwij:T1",
            subject,
            "TCSF-1:G1",
            RoomIdentity.Create("Lab 1"),
            span);

        var group2Lesson = new TimetableActivity(
            "act-g2",
            "tafwij:T1",
            subject,
            "TCSF-1:G2",
            RoomIdentity.Create("Lab 2"),
            span);

        var document = new TimetableDocument
        {
            Activities = [group1Lesson, group2Lesson],
        };

        string encodedJson = TimetableDocumentCodec.Encode(document);
        TimetableDocument decoded = TimetableDocumentCodec.Decode(encodedJson);

        // Both activities must remain intact; neither is collapsed or lost
        Assert.Equal(2, decoded.Activities.Count);
        Assert.Contains(decoded.Activities, a => a.StudentsLabel == "TCSF-1:G1" && a.Room.OriginalLabel == "Lab 1");
        Assert.Contains(decoded.Activities, a => a.StudentsLabel == "TCSF-1:G2" && a.Room.OriginalLabel == "Lab 2");
    }

    [Fact]
    public void AdjacentSameLabelLessonsWithDifferentRoomsStayDistinct()
    {
        string v3Json = """
        {
          "version": 3,
          "timetables": {
            "tafwij:T1": {
              "الاثنين": {
                "morning": {
                  "H1": { "subject": "الرياضيات", "students": "TC1", "room": "Salle 1", "subjectCode": "MATH" },
                  "H2": { "subject": "الرياضيات", "students": "TC1", "room": "Salle 2", "subjectCode": "MATH" }
                }
              }
            }
          }
        }
        """;

        TimetableDocument document = TimetableDocumentCodec.Decode(v3Json);

        // Both slots are distinct 1-period lessons with their respective rooms
        Assert.Equal(2, document.Activities.Count);
        TimetableActivity h1 = Assert.Single(document.Activities, a => a.Span.StartSlot == "H1");
        TimetableActivity h2 = Assert.Single(document.Activities, a => a.Span.StartSlot == "H2");

        Assert.Equal("Salle 1", h1.Room.OriginalLabel);
        Assert.Equal("Salle 2", h2.Room.OriginalLabel);
        Assert.Equal(1, h1.Span.Duration);
        Assert.Equal(1, h2.Span.Duration);
    }

    [Fact]
    public void ArabicAndXmlSpecialCharactersArePreservedWithoutMangling()
    {
        string originalSubject = "علوم الحياة & الأرض <تجريبية>";
        string originalTeacher = "مريم العلمي / العلمي & شركاؤه";
        string originalRoom = "قاعة 10 <مختبر>";
        string originalStudents = "1BAC-SM-1:G1 & G2";

        var span = TimetableSpan.Create("الأربعاء", DayPeriod.Afternoon, "H1", 2);
        var subject = new SubjectIdentity("SVT", originalSubject, originalSubject);
        var room = RoomIdentity.Create(originalRoom);

        var activity = new TimetableActivity(
            "act-special",
            "tafwij:SPECIAL",
            subject,
            originalStudents,
            room,
            span,
            new TeacherIdentity("tafwij:SPECIAL", 5, originalTeacher, sourceName: originalTeacher),
            sourceMetadata: ActivitySourceMetadata.FromFet("42", tag: "tag <core> & <special>"));

        var document = new TimetableDocument
        {
            Activities = [activity],
            Teachers =
            [
                new TimetableTeacherMeta
                {
                    Key = "tafwij:SPECIAL",
                    DisplayName = originalTeacher,
                    TeacherId = 5,
                    TeacherName = originalTeacher,
                }
            ],
            TeacherMetaByKey = new Dictionary<string, TimetableTeacherMeta>(StringComparer.Ordinal)
            {
                ["tafwij:SPECIAL"] = new()
                {
                    Key = "tafwij:SPECIAL",
                    DisplayName = originalTeacher,
                    TeacherId = 5,
                    TeacherName = originalTeacher,
                }
            }
        };

        string json = TimetableDocumentCodec.Encode(document);

        // Verify JSON contains raw UTF-8 Arabic and unescaped XML characters
        Assert.Contains("علوم الحياة & الأرض <تجريبية>", json);
        Assert.Contains("مريم العلمي", json);
        Assert.Contains("قاعة 10 <مختبر>", json);
        Assert.DoesNotContain(@"\u0627", json); // No unicode escape for Arabic alef

        TimetableDocument roundTrip = TimetableDocumentCodec.Decode(json);
        TimetableActivity act = Assert.Single(roundTrip.Activities);

        Assert.Equal(originalSubject, act.Subject.SubjectName);
        Assert.Equal(originalRoom, act.Room.OriginalLabel);
        Assert.Equal(originalStudents, act.StudentsLabel);
        Assert.Equal("tag <core> & <special>", act.SourceMetadata.SourceTag);
        Assert.Equal("42", act.SourceMetadata.SourceActivityId);
    }
}
