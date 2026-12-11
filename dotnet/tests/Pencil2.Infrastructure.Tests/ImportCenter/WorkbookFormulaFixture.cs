using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace Pencil2.Infrastructure.Tests.ImportCenter;

internal static class WorkbookFormulaFixture
{
    internal const string ExternalReference = "'[External.xlsx]Sheet1'!A1";

    internal static void ReplaceUncachedFormula(
        string path, string sheetName, string cellReference, string formula)
    {
        // Use workbook XML so the fixture can represent formulas ClosedXML's setter rejects.
        using SpreadsheetDocument document = SpreadsheetDocument.Open(path, isEditable: true);
        WorkbookPart workbook = document.WorkbookPart!;
        Sheet sheet = workbook.Workbook.Sheets!.Elements<Sheet>()
            .Single(candidate => candidate.Name?.Value == sheetName);
        WorksheetPart worksheet = (WorksheetPart)workbook.GetPartById(sheet.Id!.Value!);
        Cell cell = worksheet.Worksheet.Descendants<Cell>().Single(
            candidate => candidate.CellReference?.Value == cellReference);
        cell.CellFormula = new CellFormula(formula);
        cell.CellValue = null;
        worksheet.Worksheet.Save();
    }
}
