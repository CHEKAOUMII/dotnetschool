using System.Text.Json;
using Pencil2.Application.Auth;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.Application.Tests.Timetable;

public sealed class TimetableJsonChangeReportExporterTests
{
    private readonly ITimetableValidator _validator = new TimetableValidator();

    [Fact]
    public void ExportParsesCleanlyAndCorrectlyCategorizesPendingVsCommittedOperations()
    {
        var document = new TimetableDocument
        {
            Teachers =
            [
                new TimetableTeacherMeta
                {
                    Key = "dbteacher:101",
                    DisplayName = "الأستاذ كمال الدين",
                },
            ],
        };

        var committedOp = TimetableOperation.Create(
            TimetableOperationKind.AddLesson,
            "dbteacher:101",
            "إضافة حصة مثبتة",
            ["act-comm-1"],
            [],
            [
                new TimetableActivity(
                    id: "act-comm-1",
                    teacherKey: "dbteacher:101",
                    subject: new SubjectIdentity("S1", "التربية الإسلامية", "islamique"),
                    studentsLabel: "1APIC-1",
                    room: new RoomIdentity("قاعة 1"),
                    span: TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, "H1", 1)),
            ]);

        var pendingOp = TimetableOperation.Create(
            TimetableOperationKind.MoveLesson,
            "dbteacher:101",
            "نقل حصة قيد المراجعة",
            ["act-pend-2"],
            [],
            [
                new TimetableActivity(
                    id: "act-pend-2",
                    teacherKey: "dbteacher:101",
                    subject: new SubjectIdentity("S2", "الرياضيات", "math"),
                    studentsLabel: "1APIC-2",
                    room: new RoomIdentity("قاعة 2"),
                    span: TimetableSpan.Create(TimetableDays.Tuesday, DayPeriod.Afternoon, "H3", 1)),
            ]);

        string json = TimetableJsonChangeReportExporter.Export(
            document,
            pendingOperations: [pendingOp],
            committedOperations: [committedOp],
            schoolYear: "2025-2026",
            cycleCode: CycleCodes.Collegial,
            actor: "admin_user",
            hasUnsavedChanges: true);

        Assert.NotEmpty(json);

        // 1. Verify JSON deserialization
        using var jsonDoc = JsonDocument.Parse(json);
        JsonElement root = jsonDoc.RootElement;

        // 2. Schema version and review disclaimer
        Assert.Equal(1, root.GetProperty("reportSchemaVersion").GetInt32());
        Assert.Equal("TimetableChangeReport", root.GetProperty("reportType").GetString());
        string? disclaimer = root.GetProperty("disclaimer").GetString();
        Assert.NotNull(disclaimer);
        Assert.Contains("human and audit review", disclaimer);
        Assert.Contains("NOT an automatic replayable backup", disclaimer);

        // 3. Metadata validation
        JsonElement meta = root.GetProperty("metadata");
        Assert.Equal("2025-2026", meta.GetProperty("schoolYear").GetString());
        Assert.Equal(CycleCodes.Collegial, meta.GetProperty("cycleCode").GetString());
        Assert.Equal("admin_user", meta.GetProperty("actor").GetString());
        Assert.True(meta.GetProperty("hasUnsavedChanges").GetBoolean());
        Assert.Equal(1, meta.GetProperty("pendingCount").GetInt32());
        Assert.Equal(1, meta.GetProperty("committedCount").GetInt32());

        // 4. Pending operations array
        JsonElement pendingArray = root.GetProperty("pendingOperations");
        Assert.Equal(1, pendingArray.GetArrayLength());
        JsonElement p0 = pendingArray[0];
        Assert.Equal("MoveLesson", p0.GetProperty("kind").GetString());
        Assert.Equal("Pending", p0.GetProperty("state").GetString());
        Assert.Equal("الأستاذ كمال الدين", p0.GetProperty("resource").GetString());
        Assert.Equal("الرياضيات", p0.GetProperty("subject").GetString());

        // 5. Committed operations array
        JsonElement committedArray = root.GetProperty("committedOperations");
        Assert.Equal(1, committedArray.GetArrayLength());
        JsonElement c0 = committedArray[0];
        Assert.Equal("AddLesson", c0.GetProperty("kind").GetString());
        Assert.Equal("Committed", c0.GetProperty("state").GetString());
        Assert.Equal("الأستاذ كمال الدين", c0.GetProperty("resource").GetString());
        Assert.Equal("التربية الإسلامية", c0.GetProperty("subject").GetString());

        // 6. Legible Arabic text without unicode escaping
        Assert.Contains("التربية الإسلامية", json);
        Assert.Contains("الأستاذ كمال الدين", json);
        Assert.DoesNotContain("dbteacher:101", json);
    }

    [Fact]
    public void ExportFromWorkspaceReadsSessionDetailsAndActorContext()
    {
        var workspace = new TimetableWorkspace(_validator, "2025-2026", CycleCodes.Collegial);
        var document = new TimetableDocument
        {
            Teachers = [new TimetableTeacherMeta { Key = "t1", DisplayName = "أستاذ بدر" }],
        };
        workspace.Initialize(document, revision: 1, generationId: "gen-1");

        var actor = new ActorContext(1, CycleCodes.Collegial, new HashSet<string> { "directeur" }, "supervisor");
        string json = TimetableJsonChangeReportExporter.Export(workspace, actor);

        using var jsonDoc = JsonDocument.Parse(json);
        JsonElement meta = jsonDoc.RootElement.GetProperty("metadata");
        Assert.Equal("supervisor", meta.GetProperty("actor").GetString());
        Assert.False(meta.GetProperty("hasUnsavedChanges").GetBoolean());
        Assert.Equal(0, meta.GetProperty("pendingCount").GetInt32());
        Assert.Equal(0, meta.GetProperty("committedCount").GetInt32());
    }

    [Fact]
    public async Task ExportCancellationOrFailureDoesNotMutateWorkspace()
    {
        var workspace = new TimetableWorkspace(_validator, "2025-2026", CycleCodes.Collegial);
        var document = new TimetableDocument
        {
            Teachers = [new TimetableTeacherMeta { Key = "t1", DisplayName = "أستاذ طارق" }],
        };
        workspace.Initialize(document, revision: 4, generationId: "gen-4");

        // Add an operation
        var changeSet = TimetableChangeSet.AddLesson(
            new TimetableActivity(
                id: "act-1",
                teacherKey: "t1",
                subject: new SubjectIdentity("S1", "الإنجليزية", "anglais"),
                studentsLabel: "3APIC-1",
                room: RoomIdentity.Unassigned,
                span: TimetableSpan.Create(TimetableDays.Wednesday, DayPeriod.Morning, "H1", 1)),
            "أستاذ طارق");
        workspace.ApplyChangeSet(changeSet);

        int initialPendingCount = workspace.PendingOperations.Count;
        Assert.Equal(1, initialPendingCount);

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        using var ms = new MemoryStream();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => TimetableJsonChangeReportExporter.ExportAsync(workspace, ms, ct: cts.Token));

        // Invariants preserved
        Assert.Equal(initialPendingCount, workspace.PendingOperations.Count);
        Assert.True(workspace.CanUndo);
        Assert.True(workspace.IsDirty);
    }
}
