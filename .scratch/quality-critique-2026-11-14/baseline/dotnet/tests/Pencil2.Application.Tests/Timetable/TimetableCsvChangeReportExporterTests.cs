using Pencil2.Application.Timetable;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.Application.Tests.Timetable;

public sealed class TimetableCsvChangeReportExporterTests
{
    private static readonly string[] NewLineSeparators = ["\r\n", "\n"];
    private readonly ITimetableValidator _validator = new TimetableValidator();

    [Fact]
    public void ExportSafelyRepresentsCommasQuotesNewlinesAndArabicText()
    {
        var document = new TimetableDocument
        {
            Teachers =
            [
                new TimetableTeacherMeta
                {
                    Key = "t1",
                    DisplayName = "الأستاذ رشيد \"العلمي\"",
                },
            ],
        };

        var reports = new List<TimetableWorkspaceChangeReport>
        {
            new(
                OperationId: "op-1",
                OperationKind: TimetableOperationKind.EditLesson,
                ResourceLabel: "t1",
                Day: TimetableDays.Monday,
                Period: DayPeriod.Morning,
                SlotSummary: "H1, H2",
                State: TimetableChangeState.Pending,
                Timestamp: DateTimeOffset.UtcNow,
                Description: "تعديل الحصة,\nمع إضافة ملاحظة: \"تنبيه\"",
                AffectedActivityIds: ["a1"],
                BeforeActivities: [],
                AfterActivities:
                [
                    new TimetableActivity(
                        id: "a1",
                        teacherKey: "t1",
                        subject: new SubjectIdentity("S1", "الفيزياء, الكيمياء", "physique"),
                        studentsLabel: "TCSF-1",
                        room: new RoomIdentity("قاعة \"العلوم\""),
                        span: TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, "H1", 2)),
                ]),
        };

        string csv = TimetableCsvChangeReportExporter.Export(reports, document);

        Assert.NotEmpty(csv);
        string[] lines = csv.Split(NewLineSeparators, StringSplitOptions.RemoveEmptyEntries);

        // Header line
        Assert.StartsWith("Timestamp,State,Operation,Resource,Day,Period,Slot,Subject,Details", lines[0]);

        // Content line must contain escaped comma and quotes
        Assert.Contains("\"الفيزياء, الكيمياء\"", csv);
        Assert.Contains("\"الأستاذ رشيد \"\"العلمي\"\"\"", csv);
        Assert.Contains("\"تعديل الحصة,\nمع إضافة ملاحظة: \"\"تنبيه\"\"\"", csv);
        Assert.Contains("Pending", csv);
        Assert.Contains("Edit", csv);
    }

    [Theory]
    [InlineData("=SUM(A1:A10)", "'=SUM(A1:A10)")]
    [InlineData("+123456789", "'+123456789")]
    [InlineData("-cmd|' /C calc'!A0", "'-cmd|' /C calc'!A0")]
    [InlineData("@evil", "'@evil")]
    [InlineData("\tleadingtab", "'\tleadingtab")]
    [InlineData("\rleadingcr", "'\rleadingcr")]
    public void ExportSanitizesFormulaInjectionTriggers(string dangerousInput, string expectedPrefix)
    {
        string escaped = TimetableCsvChangeReportExporter.EscapeCsvCell(dangerousInput);

        Assert.StartsWith("'", escaped.TrimStart('"'));
        Assert.Contains(expectedPrefix.Trim('\''), escaped);
    }

    [Fact]
    public void ExportUsesCanonicalDisplayLabelsNeverRawStorageKeys()
    {
        var document = new TimetableDocument
        {
            Teachers =
            [
                new TimetableTeacherMeta
                {
                    Key = "dbteacher:54321",
                    DisplayName = "الأستاذ مراد البوعناني",
                    TeacherName = "مراد البوعناني",
                },
                new TimetableTeacherMeta
                {
                    Key = "tafwij:ALI_AHMED_",
                    DisplayName = "علي أحمد",
                },
            ],
        };

        var reports = new List<TimetableWorkspaceChangeReport>
        {
            new(
                OperationId: "op-1",
                OperationKind: TimetableOperationKind.AddLesson,
                ResourceLabel: "dbteacher:54321",
                Day: TimetableDays.Monday,
                Period: DayPeriod.Morning,
                SlotSummary: "H1",
                State: TimetableChangeState.Committed,
                Timestamp: DateTimeOffset.UtcNow,
                Description: "إضافة حصة",
                AffectedActivityIds: ["a1"],
                BeforeActivities: [],
                AfterActivities:
                [
                    new TimetableActivity(
                        id: "a1",
                        teacherKey: "dbteacher:54321",
                        subject: new SubjectIdentity("S1", "الرياضيات", "math"),
                        studentsLabel: "1APIC-1",
                        room: RoomIdentity.Unassigned,
                        span: TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, "H1", 1)),
                ]),
            new(
                OperationId: "op-2",
                OperationKind: TimetableOperationKind.MoveLesson,
                ResourceLabel: "tafwij:ALI_AHMED_",
                Day: TimetableDays.Tuesday,
                Period: DayPeriod.Afternoon,
                SlotSummary: "H3",
                State: TimetableChangeState.Pending,
                Timestamp: DateTimeOffset.UtcNow,
                Description: "نقل حصة",
                AffectedActivityIds: ["a2"],
                BeforeActivities: [],
                AfterActivities:
                [
                    new TimetableActivity(
                        id: "a2",
                        teacherKey: "tafwij:ALI_AHMED_",
                        subject: new SubjectIdentity("S2", "الفرنسية", "francais"),
                        studentsLabel: "2APIC-2",
                        room: RoomIdentity.Unassigned,
                        span: TimetableSpan.Create(TimetableDays.Tuesday, DayPeriod.Afternoon, "H3", 1)),
                ]),
        };

        string csv = TimetableCsvChangeReportExporter.Export(reports, document);

        // Verify storage keys are not in the CSV
        Assert.DoesNotContain("dbteacher:54321", csv);
        Assert.DoesNotContain("tafwij:ALI_AHMED_", csv);

        // Verify canonical names appear
        Assert.Contains("مراد البوعناني", csv);
        Assert.Contains("علي أحمد", csv);
    }

    [Fact]
    public void ExportBytesEmitsUtf8WithBomByDefault()
    {
        var reports = new List<TimetableWorkspaceChangeReport>();
        byte[] bytes = TimetableCsvChangeReportExporter.ExportBytes(reports);

        // UTF-8 BOM is 0xEF, 0xBB, 0xBF
        Assert.True(bytes.Length >= 3);
        Assert.Equal(0xEF, bytes[0]);
        Assert.Equal(0xBB, bytes[1]);
        Assert.Equal(0xBF, bytes[2]);
    }

    [Fact]
    public void ExportBytesCanOmitBom()
    {
        byte[] bytes = TimetableCsvChangeReportExporter.ExportBytes(
            [], options: new TimetableCsvExportOptions(EmitBom: false));

        Assert.StartsWith("Timestamp,", System.Text.Encoding.UTF8.GetString(bytes));
    }

    [Fact]
    public async Task ExportCancellationOrFailureDoesNotMutateWorkspace()
    {
        var workspace = new TimetableWorkspace(_validator, "2025-2026", CycleCodes.Collegial);
        var document = new TimetableDocument
        {
            Teachers = [new TimetableTeacherMeta { Key = "t1", DisplayName = "أستاذ سعيد" }],
        };
        workspace.Initialize(document, revision: 2, generationId: "gen-2");

        // Add a pending operation
        var changeSet = TimetableChangeSet.AddLesson(
            new TimetableActivity(
                id: "act-1",
                teacherKey: "t1",
                subject: new SubjectIdentity("S1", "الرياضيات", "math"),
                studentsLabel: "1APIC-1",
                room: RoomIdentity.Unassigned,
                span: TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, "H1", 1)),
            "أستاذ سعيد");
        workspace.ApplyChangeSet(changeSet);

        int initialPendingCount = workspace.PendingOperations.Count;
        Assert.Equal(1, initialPendingCount);

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        using var ms = new MemoryStream();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => TimetableCsvChangeReportExporter.ExportAsync(workspace, ms, ct: cts.Token));

        // State remains intact
        Assert.Equal(initialPendingCount, workspace.PendingOperations.Count);
        Assert.True(workspace.CanUndo);
        Assert.True(workspace.IsDirty);
    }
}
