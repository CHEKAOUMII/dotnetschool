using ClosedXML.Excel;
using Pencil2.Application.Students;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Profile;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Reporting;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Reporting;

public sealed class ClosedXmlAgeRiskExporterTests
{
    [Fact]
    public void WorkbookIsRtlUsesConfiguredThresholdsAndKeepsFilteredRows()
    {
        LevelAgePolicy policy = LevelAgePolicy.Default with
        {
            RiskGapYears = 4,
            CriticalGapYears = 5,
            CompulsorySchoolingMaxAge = 18,
        };
        var student = new Student
        {
            Code = "001234",
            FullName = "=CMD()",
            BirthDate = new DateOnly(2009, 1, 1),
            Gender = "m",
            Level = "1AC",
            Section = "1AC-1",
            SchoolYear = "2024/2025",
            CycleCode = CycleCodes.Collegial,
            Status = StudentStatus.Active,
        };
        StudentAgeEvaluation evaluation = StudentAgeRiskEvaluator.Evaluate(
            student.Status, student.BirthDate, new DateOnly(2024, 12, 31), "1AC",
            [], true, policy, student.SchoolYear);
        AgeRiskExportRequest request = new(
            student.SchoolYear,
            CycleCodes.Collegial,
            "الثانوي الإعدادي",
            new Dictionary<string, string> { ["خطر السن"] = "الحرج فقط" },
            policy,
            [new AgeRiskStudent(student, evaluation)],
            "unused.xlsx");

        byte[] bytes = ClosedXmlAgeRiskExporter.BuildWorkbookBytes(request);
        using var workbook = new XLWorkbook(new MemoryStream(bytes));
        IXLWorksheet list = workbook.Worksheet("لائحة التلاميذ");

        Assert.True(list.RightToLeft);
        Assert.Contains("+4", list.Cell(5, 1).GetString() + workbook.Worksheet("ملخص المستويات").Cell(5, 7).GetString());
        Assert.Equal("001234", list.Cell(6, 1).GetString());
        Assert.False(list.Cell(6, 2).HasFormula);
        Assert.Contains("18", list.Cell(6, 10).GetString());
    }
}
