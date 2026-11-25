using System.Xml.Linq;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.Application.Tests.Timetable;

public sealed class TimetableXmlExporterTests
{
    private readonly ITimetableValidator _validator = new TimetableValidator();

    [Fact]
    public void Utf8ExportBytesDeclareTheirEncodingAndRoundTripArabic()
    {
        var document = new TimetableDocument
        {
            Teachers = [new TimetableTeacherMeta { Key = "t1", DisplayName = "أستاذ & زميل" }],
        };

        byte[] bytes = TimetableXmlExporter.ExportBytes(document);
        using var stream = new MemoryStream(bytes);
        XDocument parsed = XDocument.Load(stream);

        Assert.Equal("utf-8", parsed.Declaration?.Encoding, ignoreCase: true);
        Assert.Equal("أستاذ & زميل", parsed.Root?.Element("Teacher")?.Attribute("name")?.Value);
    }

    [Fact]
    public void ExportHandlesArabicNamesXmlSpecialCharactersAndEmptyFields()
    {
        // Setup document with Arabic text, special XML characters (&, <, >, ", '), and empty room/tag
        var document = new TimetableDocument
        {
            Version = TimetableDocument.CurrentVersion,
            Teachers =
            [
                new TimetableTeacherMeta
                {
                    Key = "t1",
                    DisplayName = "الأستاذ & زملاؤه <العلمي>",
                    SourceName = "أستاذ \"الرياضيات\" '1'",
                },
                new TimetableTeacherMeta
                {
                    Key = "t2_empty",
                    DisplayName = "أستاذ فارغ",
                },
            ],
            Activities =
            [
                new TimetableActivity(
                    id: "act-manual-1",
                    teacherKey: "t1",
                    subject: new SubjectIdentity("S1", "الفيزياء & الكيمياء <متقدم>", "physique"),
                    studentsLabel: "TCSF-1 & 2",
                    room: new RoomIdentity("قاعة \"المختبر\""),
                    span: TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, "H1", 1),
                    sourceMetadata: ActivitySourceMetadata.Manual),
                new TimetableActivity(
                    id: "act-fet-2",
                    teacherKey: "t1",
                    subject: new SubjectIdentity("S2", "الرياضيات", "math"),
                    studentsLabel: "1APIC-1:G1",
                    room: RoomIdentity.Unassigned,
                    span: TimetableSpan.Create(TimetableDays.Tuesday, DayPeriod.Afternoon, "H2", 2),
                    sourceMetadata: ActivitySourceMetadata.FromFet("404", "نظري")),
            ],
        };

        string xml = TimetableXmlExporter.Export(document, hasUnsavedChanges: false);

        Assert.NotEmpty(xml);

        // Parse with XDocument to verify valid XML syntax
        XDocument parsed = XDocument.Parse(xml);
        Assert.NotNull(parsed.Root);
        Assert.Equal("Teachers_Timetable", parsed.Root.Name.LocalName);

        // Verify special characters properly handled
        XElement? teacher1 = parsed.Root.Elements("Teacher")
            .FirstOrDefault(t => t.Attribute("name")?.Value == "أستاذ \"الرياضيات\" '1'");
        Assert.NotNull(teacher1);

        // Teacher 2 (no activities) has full schedule with empty hours
        XElement? teacher2 = parsed.Root.Elements("Teacher")
            .FirstOrDefault(t => t.Attribute("name")?.Value == "أستاذ فارغ");
        Assert.NotNull(teacher2);
        Assert.Equal(12, teacher2.Elements("Day").Count());
    }

    [Fact]
    public void ExportPreservesExternalFetActivityIdsAndDoesNotMasqueradeInternalManualIds()
    {
        const string externalFetId = "FET_999";
        const string internalManualId = "manual_act_guid_12345";

        var document = new TimetableDocument
        {
            Version = TimetableDocument.CurrentVersion,
            Teachers =
            [
                new TimetableTeacherMeta { Key = "t1", DisplayName = "أستاذ خالد" },
            ],
            Activities =
            [
                new TimetableActivity(
                    id: "internal-id-for-fet-lesson",
                    teacherKey: "t1",
                    subject: new SubjectIdentity("M1", "الرياضيات", "math"),
                    studentsLabel: "TCSF-1",
                    room: RoomIdentity.Unassigned,
                    span: TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, "H1", 1),
                    sourceMetadata: ActivitySourceMetadata.FromFet(externalFetId, "عام")),
                new TimetableActivity(
                    id: internalManualId,
                    teacherKey: "t1",
                    subject: new SubjectIdentity("M2", "اللغة العربية", "arabe"),
                    studentsLabel: "TCSF-2",
                    room: RoomIdentity.Unassigned,
                    span: TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, "H2", 1),
                    sourceMetadata: ActivitySourceMetadata.Manual),
            ],
        };

        string xml = TimetableXmlExporter.Export(document, hasUnsavedChanges: false);
        XDocument parsed = XDocument.Parse(xml);

        // Check H1: has external FET ID
        XElement? h1Activity = parsed.Descendants("Hour")
            .First(h => h.Attribute("name")?.Value == "H1")
            .Element("Activity");
        Assert.NotNull(h1Activity);
        Assert.Equal(externalFetId, h1Activity.Attribute("id")?.Value);
        Assert.Null(h1Activity.Attribute("internal_id"));

        // Check H2: manual activity does NOT have id="manual_act_guid_12345"
        XElement? h2Activity = parsed.Descendants("Hour")
            .First(h => h.Attribute("name")?.Value == "H2")
            .Element("Activity");
        Assert.NotNull(h2Activity);
        Assert.Null(h2Activity.Attribute("id")); // MUST NOT masquerade internal ID as FET id
        Assert.Equal(internalManualId, h2Activity.Attribute("internal_id")?.Value);
    }

    [Fact]
    public void ExportEmitsUnsavedDraftWarningWhenWorkspaceIsDirty()
    {
        var workspace = new TimetableWorkspace(_validator, "2025-2026", CycleCodes.Collegial);
        var document = new TimetableDocument
        {
            Teachers = [new TimetableTeacherMeta { Key = "t1", DisplayName = "أستاذ رشيد" }],
        };
        workspace.Initialize(document, revision: 1, generationId: "gen-1");

        // Workspace initially clean
        string cleanXml = TimetableXmlExporter.Export(workspace);
        XDocument cleanParsed = XDocument.Parse(cleanXml);
        Assert.Null(cleanParsed.Root?.Attribute("hasUnsavedChanges"));
        Assert.Null(cleanParsed.Root?.Attribute("unsavedDraftWarning"));

        // Apply an edit to make workspace dirty
        var changeSet = TimetableChangeSet.AddLesson(
            new TimetableActivity(
                id: "act-new",
                teacherKey: "t1",
                subject: new SubjectIdentity("S1", "الرياضيات", "math"),
                studentsLabel: "TCSF-1",
                room: RoomIdentity.Unassigned,
                span: TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, "H1", 1)),
            "أستاذ رشيد");

        workspace.ApplyChangeSet(changeSet);
        Assert.True(workspace.IsDirty);

        // Export dirty workspace
        string dirtyXml = TimetableXmlExporter.Export(workspace);
        XDocument dirtyParsed = XDocument.Parse(dirtyXml);
        Assert.NotNull(dirtyParsed.Root);
        Assert.Equal("true", dirtyParsed.Root.Attribute("hasUnsavedChanges")?.Value);
        Assert.NotNull(dirtyParsed.Root.Attribute("unsavedDraftWarning"));
        Assert.Contains("WARNING: This export contains unsaved changes", dirtyXml);
    }

    [Fact]
    public void ExportPreservesMultiPeriodAndGroupLabelsInXmlStructure()
    {
        var document = new TimetableDocument
        {
            Version = TimetableDocument.CurrentVersion,
            Teachers =
            [
                new TimetableTeacherMeta
                {
                    Key = "t_alpha",
                    DisplayName = "أستاذ ألف",
                    SourceName = "أستاذ ألف",
                },
            ],
            Activities =
            [
                // Multi-period lesson (duration 2: H1, H2) with 2 subgroups
                new TimetableActivity(
                    id: "act-joint-101",
                    teacherKey: "t_alpha",
                    subject: new SubjectIdentity("SUB01", "علوم الحياة والأرض", "SVT"),
                    studentsLabel: "TCSF-1:G1, TCSF-1:G2",
                    room: new RoomIdentity("مختبر 1"),
                    span: TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, "H1", 2),
                    sourceMetadata: ActivitySourceMetadata.FromFet("101", "عملي")),
            ],
        };

        string xml = TimetableXmlExporter.Export(document, hasUnsavedChanges: false);
        XDocument parsed = XDocument.Parse(xml);

        XElement mondayMorning = parsed.Descendants("Day")
            .First(d => d.Attribute("name")?.Value == "الاثنين_m");

        // Both H1 and H2 contain the activity with FET id 101, tag, room, and 2 subgroup student elements
        XElement hour1 = mondayMorning.Elements("Hour").First(h => h.Attribute("name")?.Value == "H1");
        XElement hour2 = mondayMorning.Elements("Hour").First(h => h.Attribute("name")?.Value == "H2");

        Assert.Equal("101", hour1.Element("Activity")?.Attribute("id")?.Value);
        Assert.Equal("101", hour2.Element("Activity")?.Attribute("id")?.Value);

        Assert.Equal("عملي", hour1.Element("Activity_Tag")?.Attribute("name")?.Value);
        Assert.Equal("مختبر 1", hour1.Element("Room")?.Attribute("name")?.Value);

        string[] h1Students = hour1.Elements("Students").Select(s => s.Attribute("name")?.Value ?? "").ToArray();
        Assert.Contains("TCSF-1:G1", h1Students);
        Assert.Contains("TCSF-1:G2", h1Students);
    }

    [Fact]
    public void ExportSupportsFrenchDayNamingOption()
    {
        var document = new TimetableDocument
        {
            Teachers = [new TimetableTeacherMeta { Key = "t1", DisplayName = "أستاذ فريد" }],
            Activities =
            [
                new TimetableActivity(
                    id: "act-1",
                    teacherKey: "t1",
                    subject: new SubjectIdentity("S1", "التاريخ", "histoire"),
                    studentsLabel: "3APIC-1",
                    room: RoomIdentity.Unassigned,
                    span: TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, "H1", 1),
                    sourceMetadata: ActivitySourceMetadata.FromFet("55")),
            ],
        };

        var options = new TimetableXmlExportOptions(
            DayNamingStyle: TimetableXmlDayNamingStyle.FrenchSuffix);
        string xml = TimetableXmlExporter.Export(document, hasUnsavedChanges: false, options);

        XDocument parsed = XDocument.Parse(xml);
        XElement teacher = Assert.Single(parsed.Descendants("Teacher"));
        XElement mondayMorning = Assert.Single(teacher.Elements("Day"), d => d.Attribute("name")?.Value == "lundi_m");
        Assert.NotNull(mondayMorning);
    }

    [Fact]
    public async Task ExportCancellationOrFailureDoesNotMutateWorkspace()
    {
        var workspace = new TimetableWorkspace(_validator, "2025-2026", CycleCodes.Collegial);
        var document = new TimetableDocument
        {
            Teachers = [new TimetableTeacherMeta { Key = "t1", DisplayName = "أستاذ حميد" }],
            Activities =
            [
                new TimetableActivity(
                    id: "act-1",
                    teacherKey: "t1",
                    subject: new SubjectIdentity("S1", "الفيزياء", "physique"),
                    studentsLabel: "TCSF-1",
                    room: RoomIdentity.Unassigned,
                    span: TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, "H1", 1)),
            ],
        };
        workspace.Initialize(document, revision: 3, generationId: "gen-3");

        int initialRevision = workspace.CurrentRevision;
        int initialActivitiesCount = workspace.DraftDocument.Activities.Count;
        bool initialCanUndo = workspace.CanUndo;

        using var cts = new CancellationTokenSource();
        cts.Cancel(); // Cancel beforehand

        using var ms = new MemoryStream();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => TimetableXmlExporter.ExportAsync(workspace, ms, ct: cts.Token));

        // Invariants: draft, baseline, revision, undo history MUST remain intact
        Assert.Equal(initialRevision, workspace.CurrentRevision);
        Assert.Equal(initialActivitiesCount, workspace.DraftDocument.Activities.Count);
        Assert.Equal(initialCanUndo, workspace.CanUndo);
        Assert.Empty(workspace.PendingOperations);
    }
}
