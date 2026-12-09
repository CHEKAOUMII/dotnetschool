using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Documents;
using Pencil2.App.Common.Documents;
using Pencil2.App.Staff;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Staff;
using Pencil2.Domain.Common;
using Pencil2.Domain.Teachers;
using QuestPDF.Fluent;
using Xunit;

namespace Pencil2.App.Tests.Staff;

public sealed class StaffMinutesRosterTests
{
    private const string Year = "2026/2027";
    private const string Arabic = "اللغة العربية";
    private const string French = "اللغة الفرنسية";
    private const string Missing = "مادة غير محددة";
    private static readonly DateOnly ReportDate = new(2026, 11, 29);

    [Fact]
    public void TeachingMinutesRequireOneSubjectAndNameItInTheTitle()
    {
        Teacher[] teachers =
        [
            Teacher(1, "سلمى كريم", French),
            Teacher(2, "ليلى أمين", French, $" {Arabic} "),
            Teacher(3, "أمينة علوي", Arabic),
            Teacher(4, "محمد رزقي", " "),
        ];
        IReadOnlyList<StaffEmployeeGroup> options = StaffMinutesRoster.SubjectOptions(teachers);
        Assert.Equal(new[] { Arabic, French, Missing }, options.Select(option => option.Name));
        Assert.Empty(StaffMinutesRoster.BuildTeaching(teachers, null));
        IReadOnlyList<StaffMinutesRosterRow> arabic = StaffMinutesRoster.BuildTeaching(teachers, Arabic);
        Assert.Equal(new[] { (1, 3), (2, 2) }, arabic.Select(row => (row.Number, row.Teacher.Id)));

        IReadOnlyList<StaffMinutesRosterRow> filtered = StaffMinutesRoster.BuildTeaching(teachers, French);
        StaffMinutesLayout layout = StaffMinutesLayout.DefaultFor(StaffMinutesKind.TeachingEntry) with { BlankAddresses = true };
        var type = new StaffMinutesType(StaffMinutesKind.TeachingEntry, "دخول");
        StaffDocumentContent document = StaffDocumentContent.Minutes(type, Year, ReportDate, layout, filtered, French);
        Assert.Equal($"محضر الدخول الخاص بمادة {French}", document.Title);
        Assert.Throws<BusinessRuleException>(() =>
            StaffDocumentContent.Minutes(type, Year, ReportDate, layout, filtered, null));
        Assert.Throws<BusinessRuleException>(() =>
            StaffDocumentContent.Minutes(type, Year, ReportDate, layout, [.. arabic, .. filtered], French));
        Assert.Equal("محضر الدخول لهيئة التدريس دون مادة محددة", type.RosterTitle(Missing));
        string[] expectedHeaders = ["رقم", "الاسم والنسب", "رقم التأجير", "رقم البطاقة الوطنية", "التخصص",
            "العنوان الشخصي", "الهاتف", "التوقيع", "ملاحظات"];
        Assert.Equal(expectedHeaders, document.Headers);
        Assert.Equal(new[] { "1", "سلمى كريم", "10001", "AB000001", French, "", "0600000001", "", "" },
            Assert.Single(document.Rows));

        Assert.Equal(4, StaffMinutesRoster.BuildAdministration(teachers).Count);
        Assert.Contains(StaffMinutesColumn.Function, StaffMinutesLayout.DefaultFor(StaffMinutesKind.AdministrationEntry).Columns);
    }

    [Fact]
    public void OfficeAndPrintUseTheSameMinutesHeadingAndDate()
    {
        WpfTestApp.Run(() =>
        {
            var type = new StaffMinutesType(StaffMinutesKind.AdministrationEntry, "دخول");
            StaffDocumentContent content = StaffDocumentContent.Minutes(
                type, Year, ReportDate, StaffMinutesLayout.DefaultFor(type.Kind),
                StaffMinutesRoster.BuildAdministration([Teacher(1, "سلمى كريم", French)]), subject: null);
            DocumentBrandingSnapshot branding = DocumentBrandingSnapshot.Empty;
            StaffOfficeDocument office = content.ToOfficeDocument(branding);
            Paragraph[] paragraphs = content.BuildPrintDocument(branding).Blocks.OfType<Paragraph>().ToArray();

            Assert.Equal("محضر الدخول الخاص بهيئة الإدارة والخدمات للموسم الدراسي:", office.Title);
            Assert.Equal($"{office.Title} {office.SchoolYear}", InlineText(paragraphs[0]));
            Assert.Equal("في: 2026-11-29", office.Context);
            Assert.Contains(paragraphs, paragraph => InlineText(paragraph) == office.Context);
        });

        static string InlineText(Paragraph paragraph) =>
            new TextRange(paragraph.ContentStart, paragraph.ContentEnd).Text.TrimEnd('\r', '\n');
    }

    [Fact]
    public void TeachingMinutesGenerateMultiplePagesWithTheConfiguredColumns()
    {
        WpfTestApp.Run(() =>
        {
            var teachers = Enumerable.Range(1, 33).Select(index =>
                Teacher(index, $"أستاذ {index}", index % 2 == 0 ? Arabic : French));
            StaffMinutesLayout layout = new([StaffMinutesColumn.Name, StaffMinutesColumn.Address,
                StaffMinutesColumn.Specialty, StaffMinutesColumn.Signature], false);
            StaffDocumentContent content = StaffDocumentContent.Minutes(
                new(StaffMinutesKind.TeachingExit, "خروج"), Year, ReportDate, layout,
                StaffMinutesRoster.BuildTeaching(teachers, French), French);
            Assert.Equal($"محضر الخروج الخاص بمادة {French}", content.Title);
            var metadata = new PdfDocumentMetadata
            {
                Kind = content.Kind,
                Title = content.Title,
                Context = content.Context,
                SchoolYear = content.SchoolYear,
                CapturedAt = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero),
                SuggestedFileName = "staff-minutes.pdf",
                Branding = DocumentBrandingSnapshot.Empty with { SchoolName = "الثانوية التأهيلية النموذجية" },
            };
            PdfFontRegistry.EnsureRegistered();
            byte[] pdf = content.CreatePdfDocument(metadata).GeneratePdf();
            Assert.True(Regex.Count(Encoding.Latin1.GetString(pdf), @"/Type\s*/Page\b") > 1);
            string[] expectedHeaders = ["رقم", "الاسم والنسب", "العنوان الشخصي", "التخصص", "التوقيع"];
            Assert.Equal(expectedHeaders, content.Headers);
            Assert.Equal("17", content.Rows[^1][0]);
            Assert.All(content.Rows, row => Assert.Equal(French, row[3]));
        });
    }

    [Fact]
    public void StaffEmployeeOptionGroupPrefersTrimmedSpecialtyAndFallsBackToTeachingGroup()
    {
        var withSpecialty = new StaffEmployeeOption(new Teacher
        {
            Id = 1,
            SchoolYear = Year,
            FullName = "أستاذة 1",
            FunctionCode = "E001",
            Subject = "العلوم",
            SpecialtySubject = "  الفيزياء  ",
        });
        var withSubjectOnly = new StaffEmployeeOption(new Teacher
        {
            Id = 2,
            SchoolYear = Year,
            FullName = "أستاذ 2",
            FunctionCode = "E001",
            Subject = "  الرياضيات ",
            SpecialtySubject = "   ",
        });
        var ungrouped = new StaffEmployeeOption(new Teacher
        {
            Id = 3,
            SchoolYear = Year,
            FullName = "أستاذ 3",
            FunctionCode = "E001",
            Subject = " ",
            SpecialtySubject = null,
        });

        Assert.Equal("الفيزياء", withSpecialty.Group);
        Assert.Equal("الرياضيات", withSubjectOnly.Group);
        Assert.Equal("هيئة التدريس", ungrouped.Group);
    }

    [Fact]
    public void AdministrativeRosterIsSortedWithArabicOrder()
    {
        Teacher[] admins =
        [
            new() { Id = 1, SchoolYear = Year, FullName = "يوسف العلمي", ScopeType = "institution_wide" },
            new() { Id = 2, SchoolYear = Year, FullName = "أحمد بوزيد", ScopeType = "institution_wide" },
            new() { Id = 3, SchoolYear = Year, FullName = "سعيد أمين", ScopeType = "institution_wide" },
        ];

        IReadOnlyList<StaffMinutesRosterRow> built = StaffMinutesRoster.BuildAdministration(admins);

        Assert.Equal([2, 3, 1], built.Select(row => row.Teacher.Id).ToArray());
        Assert.Equal([1, 2, 3], built.Select(row => row.Number).ToArray());
    }

    [Fact]
    public void MinutesDocumentPreservesRtlForMixedArabicCellsAndKeepWithNextOnFooterDate()
    {
        WpfTestApp.Run(() =>
        {
            Teacher teacher = new()
            {
                Id = 1,
                SchoolYear = Year,
                FullName = "فاطمة الزهراء",
                Subject = Arabic,
                Ppr = "10001",
                Cin = "AB000001",
                Address = "A12 حي السلام",
                Phone = "0600000001",
            };
            StaffMinutesLayout layout = StaffMinutesLayout.DefaultFor(StaffMinutesKind.TeachingEntry);
            IReadOnlyList<StaffMinutesRosterRow> rows = StaffMinutesRoster.BuildTeaching([teacher], Arabic);
            var content = StaffDocumentContent.Minutes(
                new(StaffMinutesKind.TeachingEntry, "دخول"), Year, ReportDate, layout, rows, Arabic);
            FlowDocument doc = content.BuildPrintDocument(
                DocumentBrandingSnapshot.Empty with { SchoolName = "المؤسسة" });

            Table table = doc.Blocks.OfType<Table>().Single();
            TableRow dataRow = table.RowGroups[0].Rows[1];
            Paragraph addressParagraph = dataRow.Cells
                .SelectMany(c => c.Blocks.OfType<Paragraph>())
                .Single(p => new TextRange(p.ContentStart, p.ContentEnd).Text.Contains("حي السلام", StringComparison.Ordinal));
            Assert.DoesNotContain(addressParagraph.Inlines.OfType<Span>(),
                span => span.FlowDirection == FlowDirection.LeftToRight);

            Paragraph footerDate = doc.Blocks.OfType<Paragraph>()
                .Single(p => new TextRange(p.ContentStart, p.ContentEnd).Text.Contains("في:", StringComparison.Ordinal));
            Assert.True(footerDate.KeepWithNext);
        });
    }

    private static Teacher Teacher(int id, string name, string subject, string? specialty = null) => new()
    {
        Id = id,
        SchoolYear = Year,
        FullName = name,
        Subject = subject,
        SpecialtySubject = specialty,
        Ppr = $"100{id:00}",
        Cin = $"AB{id:000000}",
        Address = "العنوان التجريبي",
        Phone = $"060000{id:0000}",
    };
}
