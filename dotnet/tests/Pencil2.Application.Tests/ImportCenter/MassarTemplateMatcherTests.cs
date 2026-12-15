using Pencil2.Application.ImportCenter;
using Xunit;

namespace Pencil2.Application.Tests.ImportCenter;

public sealed class MassarTemplateMatcherTests
{
    [Fact]
    public void FindHeaderRowFindsHeaderAtRow0ForStandardCsv()
    {
        var rows = new List<IReadOnlyList<string?>>
        {
            new List<string?> { "رمز مسار", "النسب", "الاسم", "الجنس", "القسم" },
            new List<string?> { "G140130899", "المعاون", "آدم", "ذكر", "1APIC-1" }
        };

        var (index, headers) = MassarTemplateMatcher.FindHeaderRow(rows);

        Assert.Equal(0, index);
        Assert.Equal("رمز مسار", headers[0]);
    }

    [Fact]
    public void FindHeaderRowFindsHeaderWithMetadataRowsAbove()
    {
        var rows = new List<IReadOnlyList<string?>>
        {
            new List<string?> { "المؤسسة", "ثانوية ابن سينا" },
            new List<string?> { "المستوى", "الأولى بكالوريا" },
            new List<string?> { "ر.ت", "الرمز", "النسب", "الإسم", "القسم" },
            new List<string?> { "1", "G140130899", "المعاون", "آدم", "1BAC-1" }
        };

        var (index, headers) = MassarTemplateMatcher.FindHeaderRow(rows);

        Assert.Equal(2, index);
        Assert.Equal("الرمز", headers[1]);
    }

    [Fact]
    public void MapHeaderPositionsBindsRolesToExpectedColumns()
    {
        var template = MassarTemplateMatcher.GetStudentTemplate();
        var headers = new List<string?> { "ر.ت", "رمز مسار", "النسب", "الاسم", "الجنس", "القسم", "تاريخ الازدياد" };

        var binding = MassarTemplateMatcher.MapHeaderPositions(headers, template);

        Assert.Equal(1, binding.ColumnPositions["code"]);
        Assert.Equal(2, binding.ColumnPositions["familyName"]);
        Assert.Equal(3, binding.ColumnPositions["firstName"]);
        Assert.Equal(4, binding.ColumnPositions["gender"]);
        Assert.Equal(5, binding.ColumnPositions["section"]);
        Assert.Equal(6, binding.ColumnPositions["birthDate"]);
        Assert.Empty(binding.MissingRequiredColumns);
    }

    [Fact]
    public void MapHeaderPositionsDetectsMissingRequiredColumns()
    {
        var template = new TemplateDefinition
        {
            Id = "test",
            Kind = "MassarStudents",
            Columns = new Dictionary<string, List<string>>
            {
                ["code"] = new() { "رمز" },
                ["fullName"] = new() { "الاسم" }
            },
            RequiredColumns = new() { "code", "fullName" }
        };

        // Missing fullName
        var headers = new List<string?> { "رمز", "القسم" };
        var binding = MassarTemplateMatcher.MapHeaderPositions(headers, template);

        Assert.Contains("fullName", binding.MissingRequiredColumns);
    }

    [Fact]
    public void ExtractMetadataExtractsValuesFromTopRows()
    {
        var rows = new List<IReadOnlyList<string?>>
        {
            new List<string?> { "المؤسسة", "ثانوية ابن سينا" },
            new List<string?> { "المستوى", "الأولى إعدادي مسار دولي" },
            new List<string?> { "القسم", "1APIC-1" },
            new List<string?> { "الموسم الدراسي", "2025/2026" },
            new List<string?> { "رمز مسار", "النسب", "الاسم" },
            new List<string?> { "G140130899", "المعاون", "آدم" }
        };

        var template = MassarTemplateMatcher.GetStudentTemplate();
        var (headerIdx, _) = MassarTemplateMatcher.FindHeaderRow(rows);
        var metadata = MassarTemplateMatcher.ExtractMetadata(rows, headerIdx, template);

        Assert.Equal("ثانوية ابن سينا", metadata.SchoolName);
        Assert.Equal("الأولى إعدادي مسار دولي", metadata.Level);
        Assert.Equal("1APIC-1", metadata.Section);
        Assert.Equal("2025/2026", metadata.SchoolYear);
    }

    [Fact]
    public void NormalizeLevelMapsStandardMoroccanLevelAliases()
    {
        Assert.Equal("الأولى إعدادي مسار دولي", MassarTemplateMatcher.NormalizeLevel("1APIC"));
        Assert.Equal("الأولى ابتدائي", MassarTemplateMatcher.NormalizeLevel("1AP"));
        Assert.Equal("الأولى باكالوريا", MassarTemplateMatcher.NormalizeLevel("1BAC"));
        Assert.Equal("الثانية باكالوريا", MassarTemplateMatcher.NormalizeLevel("2BAC"));
        Assert.Equal("الجذع المشترك العلمي", MassarTemplateMatcher.NormalizeLevel("TCS"));
        Assert.Equal("الجذع المشترك العلمي خيار فرنسية", MassarTemplateMatcher.NormalizeLevel("TCSF-1"));
        Assert.Equal("الجذع المشترك للآداب والعلوم الإنسانية", MassarTemplateMatcher.NormalizeLevel("TCLSH-1"));
        Assert.Equal("الأولى باكالوريا علوم تجريبية خيار فرنسية", MassarTemplateMatcher.NormalizeLevel("1BACSEF-1"));
        Assert.Equal("الثانية باكالوريا علوم فيزيائية خيار فرنسية", MassarTemplateMatcher.NormalizeLevel("2BACSPF-1"));
        Assert.Equal("الأولى باكالوريا آداب وعلوم إنسانية", MassarTemplateMatcher.NormalizeLevel("1BACSH"));
        Assert.Equal("الأولى باكالوريا آداب وعلوم إنسانية", MassarTemplateMatcher.NormalizeLevel("1BACSH-1"));
        Assert.Equal("الأولى باكالوريا آداب وعلوم إنسانية", MassarTemplateMatcher.NormalizeLevel("1BAC-SH-1"));
        Assert.Equal("الأولى باكالوريا آداب وعلوم إنسانية", MassarTemplateMatcher.NormalizeLevel("1BACL"));
        Assert.Equal("الثانية باكالوريا آداب وعلوم إنسانية", MassarTemplateMatcher.NormalizeLevel("2BACSH"));
        Assert.Equal("الثانية باكالوريا آداب وعلوم إنسانية", MassarTemplateMatcher.NormalizeLevel("2BACSH-2"));
        Assert.Equal("الثانية باكالوريا آداب وعلوم إنسانية", MassarTemplateMatcher.NormalizeLevel("2BAC-SH-2"));
        Assert.Equal("الثانية باكالوريا آداب", MassarTemplateMatcher.NormalizeLevel("2BACLET-1"));
    }

    private static readonly string[] SchoolCodeHeaderRow = ["رمز المؤسسة", "55443A", "", "المؤسسة", "ثانوية الفارابي"];
    private static readonly string[] SchoolYearHeaderRow = ["السنة الدراسية", "2026/2027"];
    private static readonly string[] TableHeaderRow = ["الرقم الترتيبي", "رمز مسار", "الاسم الكامل"];
    private static readonly string[] SampleStudentRow = ["1", "D123", "تلميذ تجريبي"];

    [Fact]
    public void ExtractMetadataSeparatesSchoolCodeFromSchoolName()
    {
        var rows = new List<IReadOnlyList<string>>
        {
            SchoolCodeHeaderRow,
            SchoolYearHeaderRow,
            TableHeaderRow,
            SampleStudentRow,
        };

        var template = MassarTemplateMatcher.GetStudentTemplate();
        var (headerIdx, _) = MassarTemplateMatcher.FindHeaderRow(rows);
        var metadata = MassarTemplateMatcher.ExtractMetadata(rows, headerIdx, template);

        Assert.Equal("55443A", metadata.SchoolCode);
        Assert.Equal("ثانوية الفارابي", metadata.SchoolName);
    }
}
