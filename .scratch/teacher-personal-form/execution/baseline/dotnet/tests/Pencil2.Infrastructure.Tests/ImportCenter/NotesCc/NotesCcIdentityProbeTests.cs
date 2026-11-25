using ClosedXML.Excel;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.NotesCc;
using Pencil2.Infrastructure.ImportCenter.Readers;
using Xunit;

namespace Pencil2.Infrastructure.Tests.ImportCenter.NotesCc;

public sealed class NotesCcIdentityProbeTests
{
    [Fact]
    public async Task ReadsTheIdentityCellsWithoutParsingStudentRows()
    {
        var builder = new NotesCcWorkbookBuilder
        {
            Markers = ["#1#", "#2#"],
            SchoolCode = "14007Z",
            ClassId = "aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee",
            TeachingType = "1",
            SubjectCode = "#0023#",
            YearId = "18",
            LevelCode = "2A31101110",
            SchoolName = "ثانوية اختبار",
            LevelLabel = "الثالثة إعدادي",
            ClassLabel = "3APIC-4",
            TeacherName = "أستاذ اختبار",
            SessionLabel = "الدورة الأولى",
            SubjectLabel = "الفيزياء والكيمياء",
            YearLabel = "2025/2026",
        };
        builder.AddStudent(code: "not-a-massar-code", fullName: "تلميذ 1");

        string path = builder.SaveToTemp("notescc-probe");
        try
        {
            var probe = new NotesCcIdentityProbe();
            NotesCcIdentity identity = await probe.ReadIdentityAsync(path);

            Assert.Equal("14007Z", identity.SchoolCode);
            Assert.Equal("aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee", identity.ClassId);
            Assert.Equal("1", identity.TeachingType);
            Assert.Equal("#0023#", identity.SubjectCode);
            Assert.Equal("18", identity.YearId);
            Assert.Equal("2A31101110", identity.LevelCode);
            Assert.Equal("ثانوية اختبار", identity.SchoolName);
            Assert.Equal("الثالثة إعدادي", identity.LevelLabel);
            Assert.Equal("3APIC-4", identity.Section);
            Assert.Equal("أستاذ اختبار", identity.TeacherName);
            Assert.Equal("الدورة الأولى", identity.Session);
            Assert.Equal("الفيزياء والكيمياء", identity.SubjectLabel);
            Assert.Equal("2025/2026", identity.YearLabel);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task ProbeAndReaderAgreeOnTheIdentity()
    {
        var builder = new NotesCcWorkbookBuilder
        {
            Markers = ["#1#"],
            YearLabel = "2024/2025",
            LevelCode = "3A10000000",
        };
        builder.AddStudent().WithMark("#1#", 9);

        string path = builder.SaveToTemp("notescc-probe-reader");
        try
        {
            NotesCcIdentity identity = await new NotesCcIdentityProbe().ReadIdentityAsync(path);
            ImportReadResult result = await new NotesCcReader().ReadWithMetadataAsync(path);

            Assert.Equal(NotesCcIdentity.FromMetadata(result.Metadata), identity);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task NonNotesCcWorkbooksFailAsTemplateUnknown()
    {
        string path = Path.Combine(Path.GetTempPath(), $"probe-generic-{Guid.NewGuid():N}.xlsx");
        using (var workbook = new XLWorkbook())
        {
            workbook.AddWorksheet("Feuille1").Cell("A1").Value = "x";
            workbook.SaveAs(path);
        }

        try
        {
            await Assert.ThrowsAsync<ImportTemplateException>(
                () => new NotesCcIdentityProbe().ReadIdentityAsync(path));
            await Assert.ThrowsAsync<InvalidDataException>(
                () => new NotesCcIdentityProbe().ReadIdentityAsync("~$notes.xlsx"));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
