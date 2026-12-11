using System.Text.Json;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.Application.Tests.Timetable;

public sealed class TimetableRedistributionIdentityTests
{
    [Fact]
    public void NewResolvedTeacherSurvivesWorkspaceAndCodecRoundTrip()
    {
        var workspace = Reassign(CreateDocument("2BAC-1"));
        var decoded = RoundTrip(workspace);
        AssertTeacher(decoded);
    }

    [Fact]
    public void ResolvedTeacherReplacesUnresolvedMetadataAndPreservesUnknownFields()
    {
        var document = CreateDocument("2BAC-1");
        document.TeacherMetaByKey = new Dictionary<string, TimetableTeacherMeta>
        {
            ["target"] = new() { Key = "target", DisplayName = "target", SourceName = "Imported source name", ExtensionData = new() { ["custom"] = JsonSerializer.SerializeToElement("retained") } }
        };
        var decoded = RoundTrip(Reassign(document));
        AssertTeacher(decoded);
        Assert.Equal("retained", decoded.TeacherMetaByKey["target"].ExtensionData!["custom"].GetString());
        Assert.Equal("Imported source name", decoded.TeacherMetaByKey["target"].SourceName);
    }

    [Fact]
    public void JointActivityRemainsVisibleForBothClassesAfterReassignment()
    {
        const string label = "2BAC-1 + 2BAC-2";
        var workspace = Reassign(CreateDocument(label));
        Assert.Equal(label, Assert.Single(workspace.GetClassLessons("2BAC-1")).StudentsLabel);
        Assert.Equal(label, Assert.Single(workspace.GetClassLessons("2BAC-2")).StudentsLabel);
        var decoded = RoundTrip(workspace);
        Assert.Equal(label, Assert.Single(decoded.Activities).StudentsLabel);
        AssertTeacher(decoded);
    }

    private static TimetableDocument CreateDocument(string students) => new()
    {
        Activities = [new TimetableActivity("activity", "old", new SubjectIdentity("MATH", "Math"), students,
            RoomIdentity.Create("Room 1"), TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 1))]
    };

    private static TimetableWorkspace Reassign(TimetableDocument document)
    {
        var validator = new TimetableValidator();
        var workspace = new TimetableWorkspace(validator, "2025/2026", CycleCodes.Qualifiant);
        workspace.Initialize(document, revision: 1, generationId: "gen-1");
        var rows = TimetableRedistributionRow.BuildRows(workspace.DraftDocument);
        var row = Assert.Single(rows);
        var batch = TimetableRedistributionBatchBuilder.BuildBatch(new RedistributionBatchRequest(
            workspace.DraftDocument,
            rows,
            new Dictionary<string, RedistributionCandidateTeacher> { [row.RowKey] = new(42, "target", "Teacher Name", null, false) },
            validator));
        Assert.True(batch.Success, string.Join(", ", batch.Conflicts));
        Assert.True(workspace.ApplyChangeSet(Assert.IsType<TimetableChangeSet>(batch.ChangeSet)).Success);
        return workspace;
    }

    private static TimetableDocument RoundTrip(TimetableWorkspace workspace) =>
        TimetableDocumentCodec.Decode(TimetableDocumentCodec.Encode(workspace.DraftDocument));

    private static void AssertTeacher(TimetableDocument document)
    {
        var activity = Assert.Single(document.Activities);
        Assert.Equal("target", activity.TeacherKey);
        var teacher = document.ResolveTeacher(activity.TeacherKey);
        Assert.Equal(42, teacher.TeacherId);
        Assert.Equal("Teacher Name", teacher.TeacherName);
    }
}
