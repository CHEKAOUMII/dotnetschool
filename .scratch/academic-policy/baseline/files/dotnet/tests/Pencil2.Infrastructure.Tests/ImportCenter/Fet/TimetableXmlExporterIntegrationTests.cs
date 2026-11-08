using System.Xml.Linq;
using Pencil2.Application.Timetable;
using Pencil2.Infrastructure.ImportCenter.Readers.Fet;
using Xunit;

namespace Pencil2.Infrastructure.Tests.ImportCenter.Fet;

public sealed class TimetableXmlExporterIntegrationTests
{
    [Fact]
    public void ExportRoundTripsThroughFetDocumentParserPreservingScheduleSemantics()
    {
        // 1. Build document with external FET metadata, multi-period duration, and multiple student groups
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
                new TimetableTeacherMeta
                {
                    Key = "t_beta",
                    DisplayName = "أستاذ باء",
                    SourceName = "أستاذ باء",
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
                // Single-period lesson
                new TimetableActivity(
                    id: "act-single-102",
                    teacherKey: "t_beta",
                    subject: new SubjectIdentity("SUB02", "الرياضيات", "math"),
                    studentsLabel: "1APIC-2",
                    room: new RoomIdentity("قاعة 5"),
                    span: TimetableSpan.Create(TimetableDays.Thursday, DayPeriod.Afternoon, "H3", 1),
                    sourceMetadata: ActivitySourceMetadata.FromFet("102")),
            ],
        };

        // 2. Export to XML
        string xml = TimetableXmlExporter.Export(document, hasUnsavedChanges: false);

        // 3. Re-read via FetDocumentParser
        XDocument parsedDoc = XDocument.Parse(xml);
        FetProject fetProject = FetDocumentParser.Parse(parsedDoc);

        // 4. Verify semantics match
        Assert.Equal("teachers_xml", fetProject.Format);
        Assert.Contains("أستاذ ألف", fetProject.Teachers);
        Assert.Contains("أستاذ باء", fetProject.Teachers);

        // Multi-period lesson must produce slots in both H1 and H2
        FetTimetableSlot slotH1 = Assert.Single(fetProject.Slots, s =>
            s.Teacher == "أستاذ ألف" && s.SlotKey == "H1" && s.Day == DayOfWeek.Monday);
        Assert.Equal("101", slotH1.ActivityId);
        Assert.Equal("عملي", slotH1.Tag);
        Assert.Equal("مختبر 1", slotH1.Room);
        Assert.Contains("TCSF-1:G1", slotH1.Students);
        Assert.Contains("TCSF-1:G2", slotH1.Students);

        FetTimetableSlot slotH2 = Assert.Single(fetProject.Slots, s =>
            s.Teacher == "أستاذ ألف" && s.SlotKey == "H2" && s.Day == DayOfWeek.Monday);
        Assert.Equal("101", slotH2.ActivityId);
        Assert.Equal("عملي", slotH2.Tag);
        Assert.Equal("مختبر 1", slotH2.Room);

        // Second lesson
        FetTimetableSlot slotBeta = Assert.Single(fetProject.Slots, s =>
            s.Teacher == "أستاذ باء" && s.SlotKey == "H3" && s.Day == DayOfWeek.Thursday);
        Assert.Equal("102", slotBeta.ActivityId);
        Assert.Equal("قاعة 5", slotBeta.Room);
        Assert.Contains("1APIC-2", slotBeta.Students);
    }

    [Fact]
    public void ExportWithoutSourceActivityIdsRoundTripsThroughFetDocumentParser()
    {
        var document = new TimetableDocument
        {
            Version = TimetableDocument.CurrentVersion,
            Teachers =
            [
                new TimetableTeacherMeta
                {
                    Key = "t_manual",
                    DisplayName = "أستاذ يدوي",
                },
            ],
            Activities =
            [
                new TimetableActivity(
                    id: "manual-act-id-1234",
                    teacherKey: "t_manual",
                    subject: new SubjectIdentity("SUB99", "التاريخ والجغرافيا", "HG"),
                    studentsLabel: "2APIC-3",
                    room: new RoomIdentity("قاعة 2"),
                    span: TimetableSpan.Create(TimetableDays.Wednesday, DayPeriod.Morning, "H2", 1),
                    sourceMetadata: ActivitySourceMetadata.Manual),
            ],
        };

        string xml = TimetableXmlExporter.Export(document, hasUnsavedChanges: false);
        XDocument parsedDoc = XDocument.Parse(xml);

        // Can be re-read by FetDocumentParser without failure
        FetProject fetProject = FetDocumentParser.Parse(parsedDoc);
        FetTimetableSlot slot = Assert.Single(fetProject.Slots);
        Assert.Equal("أستاذ يدوي", slot.Teacher);
        Assert.Equal(DayOfWeek.Wednesday, slot.Day);
        Assert.Equal("H2", slot.SlotKey);
        Assert.Equal("التاريخ والجغرافيا", slot.Subject);
        Assert.Equal("قاعة 2", slot.Room);
        Assert.Contains("2APIC-3", slot.Students);
        Assert.Equal("manual-act-id-1234", slot.ActivityId); // Read from internal_id
    }
}
