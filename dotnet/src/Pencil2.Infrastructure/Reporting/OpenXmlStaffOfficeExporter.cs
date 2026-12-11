using System.IO;
using System.Xml;
using ClosedXML.Excel;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Pencil2.Application.Staff;

namespace Pencil2.Infrastructure.Reporting;

public sealed class OpenXmlStaffOfficeExporter : IStaffOfficeExporter
{
    public void Write(string path, StaffOfficeDocument document, StaffOfficeFormat format, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (format is not (StaffOfficeFormat.Excel or StaffOfficeFormat.Word))
        {
            throw new ArgumentOutOfRangeException(nameof(format));
        }

        AtomicFileStaging.WriteAtomic(path, stagingPath =>
        {
            switch (format)
            {
                case StaffOfficeFormat.Excel:
                    WriteExcel(stagingPath, document, ct);
                    break;
                case StaffOfficeFormat.Word:
                    WriteWord(stagingPath, document, ct);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(format));
            }
        }, ct);
    }

    private static void WriteExcel(string path, StaffOfficeDocument document, CancellationToken ct)
    {
        int columnCount = Math.Max(1, document.Headers.Count);
        using XLWorkbook workbook = new();
        IXLWorksheet sheet = workbook.Worksheets.Add(document.IsFrench ? "Attestation" : "الوثيقة");
        sheet.RightToLeft = !document.IsFrench;
        int row = 1;
        foreach (string line in HeadingLines(document))
        {
            IXLRange heading = sheet.Range(row, 1, row, columnCount).Merge();
            heading.FirstCell().Value = line;
            heading.Style.Alignment.WrapText = true;
            sheet.Row(row).Height = 29;
            row++;
        }
        for (int index = 0; index < document.Headers.Count; index++)
        {
            sheet.Cell(row, index + 1).Value = document.Headers[index];
        }
        IXLRange headers = sheet.Range(row, 1, row, columnCount);
        headers.Style.Font.Bold = true;
        headers.Style.Fill.BackgroundColor = XLColor.LightGray;
        sheet.SheetView.FreezeRows(row);

        foreach (string[] values in document.Rows)
        {
            ct.ThrowIfCancellationRequested();
            row++;
            for (int column = 0; column < values.Length; column++)
            {
                IXLCell cell = sheet.Cell(row, column + 1);
                cell.Style.NumberFormat.Format = "@";
                cell.Value = values[column];
            }
        }
        foreach (string signature in document.Signatures)
        {
            row++;
            IXLRange sigRange = sheet.Range(row, 1, row, columnCount).Merge();
            sigRange.FirstCell().Value = signature;
        }
        sheet.Columns(1, columnCount).AdjustToContents(12, 42);
        sheet.RangeUsed()!.Style.Alignment.WrapText = true;
        using FileStream stream = File.Open(path, FileMode.CreateNew, FileAccess.ReadWrite);
        workbook.SaveAs(stream);
        stream.Flush();
    }

    private static void WriteWord(string path, StaffOfficeDocument document, CancellationToken ct)
    {
        using FileStream stream = File.Open(path, FileMode.CreateNew, FileAccess.ReadWrite);
        using WordprocessingDocument word = WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document);
        MainDocumentPart part = word.AddMainDocumentPart();
        Body body = new();
        part.Document = new Document(body);
        bool rtl = !document.IsFrench;
        foreach (string line in HeadingLines(document))
        {
            body.Append(Paragraph(line, rtl, line == document.Title));
        }
        TableProperties properties = new();
        if (rtl)
        {
            properties.Append(new BiDiVisual());
        }
        properties.Append(new TableWidth { Width = "5000", Type = TableWidthUnitValues.Pct });
        properties.Append(new TableBorders(
            new TopBorder { Val = BorderValues.Single, Size = 4 },
            new LeftBorder { Val = BorderValues.Single, Size = 4 },
            new BottomBorder { Val = BorderValues.Single, Size = 4 },
            new RightBorder { Val = BorderValues.Single, Size = 4 },
            new InsideHorizontalBorder { Val = BorderValues.Single, Size = 4 },
            new InsideVerticalBorder { Val = BorderValues.Single, Size = 4 }));
        TableGrid grid = new(document.Headers.Select(_ => new GridColumn()));
        Table table = new(properties, grid);
        table.Append(WordRow(document.Headers, rtl, header: true));
        foreach (string[] row in document.Rows)
        {
            ct.ThrowIfCancellationRequested();
            table.Append(WordRow(row, rtl, header: false));
        }
        body.Append(table);
        foreach (string signature in document.Signatures)
        {
            body.Append(Paragraph(signature, rtl, bold: true));
        }
        body.Append(new SectionProperties(new PageSize
        {
            Width = document.Landscape ? 16838U : 11906U,
            Height = document.Landscape ? 11906U : 16838U,
            Orient = document.Landscape ? PageOrientationValues.Landscape : PageOrientationValues.Portrait,
        }));
        part.Document.Save();
    }

    private static TableRow WordRow(IEnumerable<string> cells, bool rtl, bool header)
    {
        TableRow row = new();
        if (header)
        {
            row.Append(new TableRowProperties(new TableHeader()));
        }
        foreach (string cell in cells)
        {
            row.Append(new TableCell(Paragraph(cell, rtl, header)));
        }
        return row;
    }

    private static Paragraph Paragraph(string text, bool rtl, bool bold)
    {
        Run run = new(new Text(SanitizeXmlText(text)) { Space = SpaceProcessingModeValues.Preserve });
        if (bold || rtl)
        {
            var properties = new RunProperties();
            if (bold)
            {
                properties.Append(new Bold(), new BoldComplexScript());
            }
            if (rtl)
            {
                properties.Append(new RightToLeftText());
            }
            run.RunProperties = properties;
        }
        return new Paragraph(new ParagraphProperties(new BiDi { Val = rtl }), run);
    }

    private static string SanitizeXmlText(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        foreach (char c in text)
        {
            if (!XmlConvert.IsXmlChar(c))
            {
                return string.Concat(text.Where(XmlConvert.IsXmlChar));
            }
        }

        return text;
    }

    private static IEnumerable<string> HeadingLines(StaffOfficeDocument document)
    {
        string year = document.IsFrench ? $"Année scolaire {document.SchoolYear}" : $"السنة الدراسية {document.SchoolYear}";
        return new[] { document.SchoolName, document.Title, year, document.Context, document.Statement }
            .OfType<string>().Where(line => !string.IsNullOrWhiteSpace(line));
    }
}
