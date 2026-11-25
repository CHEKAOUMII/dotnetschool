// Synthetic but realistic teacher profile/timetable used to verify the two-page
// personal form and the information card. The generated sample is written under
// .scratch/teacher-personal-form/execution for manual rendering review.
using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Documents;
using Pencil2.App.Common.Documents;
using Pencil2.App.Teachers.Documents;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Teachers;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Teachers;
using QuestPDF.Fluent;
using Xunit;

namespace Pencil2.App.Tests.Teachers;

public sealed class TeacherDocumentPdfTests
{
    [Theory]
    [InlineData(793.7, 1122.5)]
    [InlineData(740, 1060)]
    public void DirectPrintUsesTwoFullWidthPages(double width, double height)
    {
        WpfTestApp.Run(() =>
        {
            FlowDocument document = FlowDocumentTeacherDocumentPrintService.BuildPersonalForm(
                BuildSnapshot(personalForm: true));
            document.PageWidth = width;
            document.PageHeight = height;
            DocumentPaginator paginator = ((IDocumentPaginatorSource)document).DocumentPaginator;
            paginator.ComputePageCount();

            Assert.True(double.IsPositiveInfinity(document.ColumnWidth));
            Assert.Equal(2, paginator.PageCount);
        });
    }

    [Fact]
    public void PersonalFormGeneratesTwoA4PagesWithActualTeacherAndTimetable()
    {
        WpfTestApp.Run(() =>
        {
            PdfFontRegistry.EnsureRegistered();
            TeacherDocumentSnapshot snapshot = BuildSnapshot(personalForm: true);
            byte[] pdf = snapshot.ToPdfDocument().GeneratePdf();
            Assert.True(pdf.Length > 1000);
            Assert.Equal("%PDF-", Encoding.ASCII.GetString(pdf, 0, 5));
            Assert.Equal(2, CountPages(pdf));

            string path = WriteSamplePdf("sample-personal-form.pdf", pdf);
            Assert.True(File.Exists(path));
        });
    }
    [Fact]
    public void PersonalFormDocumentContainsStoredValuesAndNoDummyYear()
    {
        WpfTestApp.Run(() =>
        {
            TeacherDocumentSnapshot snapshot = BuildSnapshot(personalForm: true);
            FlowDocument document = FlowDocumentTeacherDocumentPrintService.BuildPersonalForm(snapshot);
            string text = CollectText(document);

            Assert.Contains("فاطمة الزهراء بنعلي", text, StringComparison.Ordinal);
            Assert.Contains("P-1024", text, StringComparison.Ordinal);
            Assert.Contains("2026/2027", text, StringComparison.Ordinal);
            Assert.Contains("2APIC-1", text, StringComparison.Ordinal);
            Assert.Contains("الرياضيات", text, StringComparison.Ordinal);
            Assert.Contains("ثانوية ابن الهيثم الإعدادية", text, StringComparison.Ordinal);
            Assert.Contains("مؤسسة النهضة", text, StringComparison.Ordinal);
            Assert.DoesNotContain("2026-2026", text, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void DocumentCaptureClonesTeacherAndProfileLists()
    {
        TeacherDocumentSnapshot source = BuildSnapshot(personalForm: true);
        Teacher clone = TeacherDocumentSnapshot.CloneTeacher(source.Teacher);
        TeacherProfileDetailsSnapshot original = source.Profile! with
        {
            Qualifications = source.Profile.Qualifications.ToList(),
        };
        TeacherProfileDetailsSnapshot? profile = TeacherDocumentSnapshot.CloneProfile(original);

        source.Teacher.FullName = "تم التغيير لاحقًا";
        ((List<TeacherQualificationEntry>)original.Qualifications).Clear();

        Assert.Equal("فاطمة الزهراء بنعلي", clone.FullName);
        Assert.Equal("P-1024", clone.Ppr);
        Assert.NotNull(profile);
        Assert.Equal(2, profile.Qualifications.Count);
    }

    [Fact]
    public void ConciseCardKeepsContactAndTranslatesStorageCodes()
    {
        WpfTestApp.Run(() =>
        {
            TeacherDocumentSnapshot snapshot = BuildSnapshot(personalForm: false) with
            {
                Options = new TeacherDocumentOptions(
                    TeacherCardScope.Concise, true, true, true, true, true),
            };
            FlowDocument document = FlowDocumentTeacherDocumentPrintService.BuildCard(snapshot);
            string text = CollectText(document);

            Assert.Contains("0612345678", text, StringComparison.Ordinal);
            Assert.Contains("f.benali@example.ma", text, StringComparison.Ordinal);
            Assert.Contains("حي المسيرة، مراكش", text, StringComparison.Ordinal);
            Assert.Contains("الإعدادي", text, StringComparison.Ordinal);
            Assert.Contains("ملف الوزارة", text, StringComparison.Ordinal);
            Assert.Contains("مكلّف", text, StringComparison.Ordinal);
            Assert.DoesNotContain("agent_xml", text, StringComparison.Ordinal);
            Assert.DoesNotContain("teaching_assignment", text, StringComparison.Ordinal);
            Assert.DoesNotContain("secondary_collegial", text, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void ComprehensiveCardGeneratesOneOrMorePages()
    {
        WpfTestApp.Run(() =>
        {
            PdfFontRegistry.EnsureRegistered();
            TeacherDocumentSnapshot snapshot = BuildSnapshot(personalForm: false);
            byte[] pdf = snapshot.ToPdfDocument().GeneratePdf();
            Assert.True(pdf.Length > 1000);
            Assert.True(CountPages(pdf) >= 1);
            WriteSamplePdf("sample-teacher-card.pdf", pdf);
        });
    }

    private static string WriteSamplePdf(string fileName, byte[] pdf)
    {
        string execution = Path.Combine(FindRepoRoot(), ".scratch", "teacher-personal-form", "execution");
        Directory.CreateDirectory(execution);
        string path = Path.Combine(execution, fileName);
        File.WriteAllBytes(path, pdf);
        return path;
    }
    private static TeacherDocumentSnapshot BuildSnapshot(bool personalForm)
    {
        const string year = "2026/2027";
        Teacher teacher = new()
        {
            Id = 7,
            SchoolYear = year,
            FullName = "فاطمة الزهراء بنعلي",
            Ppr = "P-1024",
            FullNameFr = "Fatima Zahra Benali",
            Cin = "AB123456",
            Gender = "أنثى",
            BirthDate = "1988-04-12",
            BirthPlace = "مراكش",
            Cadre = "إطار أكاديمي",
            Grade = "2",
            Echelon = 3,
            FunctionTitle = "مدرسة",
            FunctionCode = "E001",
            SpecialtySubject = "الرياضيات",
            Subject = "الرياضيات",
            HireDate = "2012-09-01",
            MaritalStatus = "متزوجة",
            Address = "حي المسيرة، مراكش",
            Phone = "0612345678",
            Email = "f.benali@example.ma",
            Source = "agent_xml",
            Active = true,
            ScopeType = "teaching_assignment",
        };
        TeacherProfileDetailsData data = new()
        {
            Nationality = "مغربية",
            SalaryScale = "10",
            InstitutionAppointmentDate = "2015-09-01",
            LastAcademicQualificationType = "إجازة مهنية",
            LastAcademicQualificationTitle = "الإجازة المهنية في التعليم",
            LastAcademicQualificationSpecialty = "الرياضيات",
            LastAcademicQualificationInstitution = "كلية علوم التربية، مراكش",
            LastAcademicQualificationYear = "2011",
            LastProfessionalQualificationTitle = "شهادة التأهيل التربوي",
            LastProfessionalQualificationSpecialty = "ديداكتيك الرياضيات",
            LastProfessionalQualificationInstitution = "المركز الجهوي للتكوين",
            LastProfessionalQualificationYear = "2013",
            InspectionScore = 16.5,
            InspectionYear = "2025",
            AdministrativeScore = 17,
            ChildrenCount = 2,
            SpouseWorksInMinistry = true,
            SpousePpr = "P-2088",
            WeeklySupportHours = 5,
            WeeklyActivityHours = 2,
            SupportNote = "دعم 2APIC-2",
            ActivityNote = "نادي الرياضيات",
            ReferenceWeeklyHours = 24,
            Notes = "بيانات تجريبية للتحقق من التخطيط.",
        };        TeacherProfileDetailsSnapshot profile = new(7, year, data,
        [
            new TeacherQualificationEntry("academic", "شهادة الباكالوريا", "علوم رياضية", "ثانوية ابن الهيثم", "2007"),
            new TeacherQualificationEntry("professional", "تكوين مستمر", "التقييم التربوي", "المركز الجهوي", "2022"),
        ],
        [
            new TeacherServiceEntry("مدرسة", "مؤسسة النهضة", "مراكش", "المديرية الإقليمية مراكش", "2012-09-01", "2015-08-31"),
            new TeacherServiceEntry("مدرسة", "ثانوية ابن الهيثم الإعدادية", "مراكش", "المديرية الإقليمية مراكش", "2015-09-01", "2019-08-31"),
            new TeacherServiceEntry("منسقة مادة", "ثانوية ابن الهيثم الإعدادية", "مراكش", "المديرية الإقليمية مراكش", "2019-09-01", "2023-08-31"),
            new TeacherServiceEntry("مدرسة", "ثانوية ابن الهيثم الإعدادية", "مراكش", "المديرية الإقليمية مراكش", "2023-09-01", "إلى الآن"),
        ],
        new DateTime(2026, 9, 1, 8, 0, 0, DateTimeKind.Utc));
        List<TeacherLessonRow> lessons = BuildLessons();
        TeacherWorkloadSummary workload = TeacherWorkloadCalculator.Calculate(
            24, lessons, data.WeeklySupportHours, data.WeeklyActivityHours);
        List<TeacherSectionSummary> sections =
        [
            new("2APIC-1", "الثانية إعدادي", "الرياضيات", 5, 28),
            new("2APIC-2", "الثانية إعدادي", "الرياضيات", 5, 30),
            new("3APIC-1", "الثالثة إعدادي", "الرياضيات", 4, 26),
            new("3APIC-2", "الثالثة إعدادي", "الرياضيات", 4, 27),
        ];
        List<TeacherInstitutionStructureRow> structure =
        [
            new("secondary_collegial", "2APIC", "الثانية إعدادي", 2, "2APIC-1، 2APIC-2"),
            new("secondary_collegial", "3APIC", "الثالثة إعدادي", 2, "3APIC-1، 3APIC-2"),
        ];        DocumentBrandingSnapshot branding = new()
        {
            Country = "المملكة المغربية",
            Ministry = "وزارة التربية الوطنية",
            Academy = "الأكاديمية الجهوية للتربية والتكوين مراكش آسفي",
            Directorate = "المديرية الإقليمية مراكش",
            SchoolName = "ثانوية ابن الهيثم الإعدادية",
            SchoolCode = "5001234",
            DirectorName = "سعاد العمراني",
            DirectorTitle = "مديرة المؤسسة",
            City = "مراكش",
            DocumentSchoolYear = year,
        };
        TeacherDocumentOptions options = new(
            TeacherCardScope.Comprehensive, true, true, true, true, true);
        return new TeacherDocumentSnapshot
        {
            DocumentSchoolYear = year,
            Cycle = "secondary_collegial",
            Context = personalForm ? "الورقة الشخصية — بيانات محفوظة" : "بطاقة جامعة — ثانوية ابن الهيثم الإعدادية",
            CapturedAt = new DateTimeOffset(2026, 11, 15, 10, 0, 0, TimeSpan.FromHours(1)),
            IsPersonalForm = personalForm,
            Teacher = teacher,
            Profile = profile,
            Affiliations = ["secondary_collegial"],
            TeachingRows = sections,
            StructureRows = structure,
            Lessons = lessons,
            Workload = workload,
            Options = options,
            DataSourceNote = "بيانات تجريبية للتحقق من التخطيط.",
            ShowSeal = false,
            Branding = branding,
        }.WithComputedInputSize();
    }
    private static List<TeacherLessonRow> BuildLessons()
    {
        DayOfWeek[] days = [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday];
        (DayPeriod Period, int Slot)[] slots =
        [
            (DayPeriod.Morning, 1), (DayPeriod.Morning, 2), (DayPeriod.Morning, 3), (DayPeriod.Morning, 4),
            (DayPeriod.Afternoon, 1), (DayPeriod.Afternoon, 2),
        ];
        string[] sections = ["2APIC-1", "2APIC-2", "3APIC-1", "3APIC-2"];
        List<TeacherLessonRow> lessons = [];
        int index = 0;
        foreach (DayOfWeek day in days)
        {
            foreach ((DayPeriod period, int slot) in slots)
            {
                string section = sections[index % sections.Length];
                lessons.Add(new TeacherLessonRow(day, TimetableDays.FromDayOfWeek(day), period,
                    $"H{slot}", slot, section, "الرياضيات", "قاعة 12", $"act-{index}", "secondary_collegial"));
                index++;
            }
        }
        return lessons;
    }

    private static int CountPages(byte[] pdf)
    {
        string text = Encoding.Latin1.GetString(pdf);
        Match pages = Regex.Match(text, @"/Type\s*/Pages\b[^>]*?/Count\s+(\d+)", RegexOptions.Singleline);
        if (pages.Success && int.TryParse(pages.Groups[1].Value, NumberStyles.Integer,
            CultureInfo.InvariantCulture, out int count))
        {
            return count;
        }
        return Regex.Count(text, @"/Type\s*/Page\b");
    }

    private static string CollectText(FlowDocument document) =>
        new TextRange(document.ContentStart, document.ContentEnd).Text;

    private static string FindRepoRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "GLOSSARY.md")))
            {
                return directory.FullName;
            }
            directory = directory.Parent;
        }
        throw new DirectoryNotFoundException("Repository root was not found.");
    }
}
