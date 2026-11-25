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
            NotesCcIdentityProbeResult result = await probe.ReadIdentityAsync(path);
            NotesCcIdentity identity = result.Identity;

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
            NotesCcIdentityProbeResult probed = await new NotesCcIdentityProbe().ReadIdentityAsync(path);
            ImportReadResult result = await new NotesCcReader().ReadWithMetadataAsync(path);

            Assert.Equal(NotesCcIdentity.FromMetadata(result.Metadata), probed.Identity);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task TheProbeFingerprintIsTheSha256OfTheProbedBytes()
    {
        var builder = new NotesCcWorkbookBuilder
        {
            Markers = ["#1#", "#2#"],
            YearLabel = "2025/2026",
        };
        builder.AddStudent().WithMark("#1#", 9);

        string path = builder.SaveToTemp("notescc-probe-fingerprint");
        try
        {
            NotesCcIdentityProbeResult result = await new NotesCcIdentityProbe().ReadIdentityAsync(path);

            string expected = Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));
            Assert.Equal(expected, result.SourceSha256);
            Assert.Equal("2025/2026", result.Identity.YearLabel);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task MutatingTheWorkbookBetweenProbeReadsChangesFingerprintAndIdentity()
    {
        string path = Path.Combine(Path.GetTempPath(), $"notescc-probe-mutation-{Guid.NewGuid():N}.xlsx");
        try
        {
            var first = new NotesCcWorkbookBuilder { Markers = ["#1#"], YearLabel = "2025/2026", SubjectLabel = "الرياضيات" };
            first.AddStudent().WithMark("#1#", 9);
            first.Save(path);

            var probe = new NotesCcIdentityProbe();
            NotesCcIdentityProbeResult before = await probe.ReadIdentityAsync(path);

            // Rewrite the same path: the workbook changed between the two probe reads.
            var second = new NotesCcWorkbookBuilder { Markers = ["#1#"], YearLabel = "2026/2027", SubjectLabel = "الفيزياء" };
            second.AddStudent().WithMark("#1#", 11);
            second.Save(path);

            NotesCcIdentityProbeResult after = await probe.ReadIdentityAsync(path);

            Assert.NotEqual(before.SourceSha256, after.SourceSha256);
            Assert.Equal("2025/2026", before.Identity.YearLabel);
            Assert.Equal("الرياضيات", before.Identity.SubjectLabel);
            Assert.Equal("2026/2027", after.Identity.YearLabel);
            Assert.Equal("الفيزياء", after.Identity.SubjectLabel);

            // The fingerprint matches the current bytes after the mutation.
            string expected = Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));
            Assert.Equal(expected, after.SourceSha256);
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
