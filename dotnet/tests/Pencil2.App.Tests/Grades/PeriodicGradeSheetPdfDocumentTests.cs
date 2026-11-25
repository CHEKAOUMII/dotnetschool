using System.Text;
using System.Windows;
using System.Windows.Documents;
using Pencil2.App.Common.Documents;
using Pencil2.App.Grades.Documents;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Grades;
using Pencil2.Application.SettingsMin;
using Pencil2.Domain.Grading;
using QuestPDF.Fluent;
using Xunit;

namespace Pencil2.App.Tests.Grades;

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class PeriodicGradeSheetPdfDocumentTests
{
    [Fact]
    public void EmptyStudentsAreRejected()
    {
        PeriodicGradeSheetDocumentData empty = BuildSheet(examCount: 2, studentCount: 0, includeActivities: false, includeGuardian: false);
        PdfDocumentMetadata meta = PeriodicGradeSheetPdfDocument.CreateMetadata(empty);
        Assert.Throws<ArgumentException>(() => new PeriodicGradeSheetPdfDocument(meta, empty));
    }

    [Fact]
    public void GeneratePdfSucceedsForPortraitAndWideLandscapeSheetsWithSealAndGuardianSignature()
    {
        PdfFontRegistry.EnsureRegistered();
        var identity = SchoolIdentity.Defaults with
        {
            Country = "المملكة المغربية",
            Ministry = "وزارة التربية الوطنية",
            Academy = "الأكاديمية الجهوية",
            Directorate = "المديرية الإقليمية",
            SchoolName = "ثانوية الفارابي",
            SchoolCode = "SCH-1",
            DirectorName = "ذ. رشيد",
            DirectorTitle = "مدير المؤسسة",
            City = "تمارة",
            Commune = "تمارة",
            SchoolYear = "2025/2026",
        };

        DocumentBrandingSnapshot branding = DocumentBrandingSnapshot.FromIdentity(identity, documentSchoolYear: "2024/2025");

        PeriodicGradeSheetDocumentData portraitData = BuildSheet(examCount: 3, studentCount: 4, includeActivities: true, includeGuardian: true);
        var portraitDoc = new PeriodicGradeSheetPdfDocument(
            PeriodicGradeSheetPdfDocument.CreateMetadata(portraitData, branding, showSeal: false),
            portraitData);
        byte[] portraitBytes = portraitDoc.GeneratePdf();
        Assert.StartsWith("%PDF-", Encoding.ASCII.GetString(portraitBytes, 0, 5), StringComparison.Ordinal);

        PeriodicGradeSheetDocumentData wideData = BuildSheet(examCount: 10, studentCount: 4, includeActivities: true, includeGuardian: true);
        var wideDoc = new PeriodicGradeSheetPdfDocument(
            PeriodicGradeSheetPdfDocument.CreateMetadata(wideData, branding, showSeal: false),
            wideData);
        ISealToggleablePdfDocument toggled = wideDoc.WithSeal(true);
        Assert.True(toggled.Metadata.ShowSeal);
        byte[] wideBytes = toggled.GeneratePdf();
        Assert.StartsWith("%PDF-", Encoding.ASCII.GetString(wideBytes, 0, 5), StringComparison.Ordinal);
    }

    [Fact]
    public void FlowDocumentPrintServiceBuildsRtlDocumentWithColumnsAndGuardianSignature()
    {
        WpfTestApp.Run(() =>
        {
            PeriodicGradeSheetDocumentData data = BuildSheet(examCount: 3, studentCount: 2, includeActivities: true, includeGuardian: true);
            var identity = new SchoolIdentity(
                Country: "المملكة المغربية",
                Ministry: "وزارة التربية الوطنية",
                Academy: "الأكاديمية",
                Directorate: "المديرية",
                SchoolName: "إعدادية النور",
                SchoolCode: "C-10",
                DirectorName: "المدير",
                DirectorTitle: "مدير المؤسسة",
                City: "فاس",
                Commune: "فاس",
                SchoolYear: "2026/2027",
                LogoScale: 100,
                SealScale: 100,
                SignatureScale: 100,
                FooterText: string.Empty);
            DocumentBrandingSnapshot branding = DocumentBrandingSnapshot.FromIdentity(identity, documentSchoolYear: "2024/2025");

            FlowDocument doc = FlowDocumentPeriodicGradeSheetPrintService.BuildDocument(data, branding, showSeal: false);
            Assert.Equal(FlowDirection.RightToLeft, doc.FlowDirection);

            string allText = new TextRange(doc.ContentStart, doc.ContentEnd).Text;
            Assert.Contains("ورقة التنقيط الدورية", allText, StringComparison.Ordinal);
            Assert.Contains("2024/2025", allText, StringComparison.Ordinal);
            Assert.DoesNotContain("2026/2027", allText, StringComparison.Ordinal);
            Assert.Contains("الفرض 3", allText, StringComparison.Ordinal);
            Assert.Contains("الأنشطة المندمجة", allText, StringComparison.Ordinal);
            Assert.Contains("توقيع الحارس العام", allText, StringComparison.Ordinal);
            Assert.Contains("توقيع الأستاذ(ة)", allText, StringComparison.Ordinal);
        });
    }

    private static PeriodicGradeSheetDocumentData BuildSheet(
        int examCount,
        int studentCount,
        bool includeActivities,
        bool includeGuardian)
    {
        List<PeriodicGradeSheetColumn> cols = [];
        for (int i = 1; i <= examCount; i++)
        {
            cols.Add(new PeriodicGradeSheetColumn($"EXAM_{i}", $"الفرض {i}", false));
        }

        if (includeActivities)
        {
            cols.Add(new PeriodicGradeSheetColumn("ACTIVITIES", "الأنشطة المندمجة", true));
        }

        List<PeriodicGradeSheetStudentRow> students = [];
        for (int i = 1; i <= studentCount; i++)
        {
            students.Add(new PeriodicGradeSheetStudentRow(i, $"M00{i}", $"التلميذ {i}", $"النسب {i}", "3APIC-1"));
        }

        return new PeriodicGradeSheetDocumentData
        {
            SchoolYear = "2024/2025",
            CycleCode = CycleCodes.Collegial,
            CycleLabel = "الثانوي الإعدادي",
            Section = "3APIC-1",
            LevelCode = "3APIC",
            LevelLabel = "الثالثة إعدادي",
            SemesterCode = "1",
            SemesterLabel = "الدورة الأولى",
            SubjectCode = "MATH",
            SubjectLabel = "الرياضيات",
            TeacherId = 1,
            TeacherName = "ذ. كريم",
            ExamCount = examCount,
            IncludeIntegratedActivities = includeActivities,
            IncludeGuardianSignature = includeGuardian,
            IsGeneralSheet = false,
            ExamCountSuggestion = new PeriodicExamCountSuggestion(true, examCount, "official", null, null),
            Columns = cols,
            Students = students,
            GeneratedAt = new DateTimeOffset(2026, 11, 10, 10, 0, 0, TimeSpan.Zero),
        };
    }
}
