using ClosedXML.Excel;
using Pencil2.Application.Profile;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Profile;
using Pencil2.Infrastructure.Reporting;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Reporting;

public sealed class ClosedXmlOrientationExporterTests
{
    [Fact]
    public async Task ExportsMassarCodesAsTextAndIncludesGroupedRowsAndStatistics()
    {
        string tempPath = Path.Combine(
            Path.GetTempPath(), $"orientation-export-{Guid.NewGuid():N}.xlsx");

        try
        {
            var exporter = new ClosedXmlOrientationExporter();
            var rows = new List<OrientationCaseDto>
            {
                new(
                    1,
                    "00123456",
                    "تلميذ أول",
                    "M",
                    "3APIC-1",
                    "3APIC",
                    "إعدادية النور",
                    11,
                    "2026/2027",
                    CycleCodes.Collegial,
                    "3APIC",
                    [new OrientationChoiceEntry(1, "TCS", "ثانوية ابن خلدون")],
                    "TCS",
                    "ثانوية ابن خلدون",
                    null,
                    null,
                    null,
                    null,
                    "TCS",
                    "ثانوية ابن خلدون",
                    OrientationDecisionStatus.Approved,
                    null,
                    DiffersFromChoices: false,
                    IsTransferred: true,
                    Average: 15.5,
                    RankNum: 2,
                    Notes: null,
                    ApprovedByUserId: 1,
                    ApprovedByName: "المدير",
                    ApprovedAtUtc: new DateTime(2027, 6, 15, 9, 0, 0, DateTimeKind.Utc),
                    UpdatedAt: new DateTime(2027, 6, 15, 9, 0, 0, DateTimeKind.Utc)),
                new(
                    2,
                    "R987654",
                    "=HYPERLINK(\"bad\")",
                    "F",
                    "3APIC-2",
                    "3APIC",
                    "إعدادية النور",
                    null,
                    "2026/2027",
                    CycleCodes.Collegial,
                    "3APIC",
                    [],
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    OrientationDecisionStatus.NoRequest,
                    null,
                    DiffersFromChoices: false,
                    IsTransferred: false,
                    Average: null,
                    RankNum: null,
                    Notes: null,
                    ApprovedByUserId: null,
                    ApprovedByName: null,
                    ApprovedAtUtc: null,
                    UpdatedAt: null),
            };

            var summary = new OrientationKpiSummary(
                TotalStudents: 2,
                NoRequestCount: 1,
                UnderReviewCount: 0,
                ApprovedCount: 1,
                TransferredCount: 1,
                DeviatedCount: 0,
                StreamStats: [new OrientationStreamStat("TCS", "الجذع المشترك العلمي", 1)],
                InstitutionStats: [new OrientationInstitutionStat("ثانوية ابن خلدون", 1, IsExternal: true)]);

            var streamLabels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["TCS"] = "الجذع المشترك العلمي",
            };

            await exporter.ExportAsync(new OrientationExportRequest(
                "2026/2027",
                CycleCodes.Collegial,
                "الثانوي الإعدادي",
                "إعدادية النور",
                OrientationExportGroupMode.ByClass,
                new OrientationCaseFilter(),
                rows,
                summary,
                streamLabels,
                new DateTime(2027, 6, 15, 10, 0, 0, DateTimeKind.Utc),
                tempPath));

            Assert.True(File.Exists(tempPath));

            using var workbook = new XLWorkbook(tempPath);
            Assert.True(workbook.TryGetWorksheet("قرارات التوجيه", out IXLWorksheet listSheet));
            Assert.True(workbook.TryGetWorksheet("الإحصائيات", out IXLWorksheet statsSheet));

            // Row 4 = group header 3APIC-1, Row 5 = columns, Row 6 = first student
            IXLCell codeCell = listSheet.Cell(6, 2);
            Assert.Equal("00123456", codeCell.GetString());
            Assert.Equal("@", codeCell.Style.NumberFormat.Format);

            // Second group starts after blank row: Row 8 = group header 3APIC-2, Row 9 = columns, Row 10 = second student
            IXLCell formulaCell = listSheet.Cell(10, 3);
            Assert.False(formulaCell.HasFormula);
            Assert.Equal(XLDataType.Text, formulaCell.DataType);
            Assert.True(formulaCell.Style.IncludeQuotePrefix);

            Assert.Equal("إجمالي التلاميذ", statsSheet.Cell(5, 1).GetString());
            Assert.Equal(2, statsSheet.Cell(5, 2).GetValue<int>());
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
    }
}
