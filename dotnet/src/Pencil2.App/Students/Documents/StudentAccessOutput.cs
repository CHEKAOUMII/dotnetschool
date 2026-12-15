using System.Globalization;
using System.Printing;
using System.Text;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using ClosedXML.Excel;
using DocumentFormat.OpenXml.Packaging;
using Microsoft.Win32;
using Pencil2.App.Common.Documents;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Students;
using A = DocumentFormat.OpenXml.Drawing;
using DW = DocumentFormat.OpenXml.Drawing.Wordprocessing;
using PIC = DocumentFormat.OpenXml.Drawing.Pictures;
using WpfImage = System.Windows.Controls.Image;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace Pencil2.App.Students.Documents;

public enum StudentAccessExportFormat { Excel, Word, Text }

public sealed class StudentAccessOutput
{
    private readonly IDocumentOutputService _preview;
    private readonly ISchoolIdentityStore _identityStore;
    private readonly IStudentAccessOutputAudit _outputAudit;
    private readonly IActorProvider _actor;
    private readonly TimeProvider _clock;
    private readonly Func<FlowDocument, string, bool>? _enqueuePrint;

    public StudentAccessOutput(
        IDocumentOutputService preview,
        ISchoolIdentityStore identityStore,
        IStudentAccessOutputAudit outputAudit,
        IActorProvider actor,
        TimeProvider clock)
        : this(preview, identityStore, outputAudit, actor, clock, enqueuePrint: null)
    {
    }

    internal StudentAccessOutput(
        IDocumentOutputService preview,
        ISchoolIdentityStore identityStore,
        IStudentAccessOutputAudit outputAudit,
        IActorProvider actor,
        TimeProvider clock,
        Func<FlowDocument, string, bool>? enqueuePrint)
    {
        _preview = preview;
        _identityStore = identityStore;
        _outputAudit = outputAudit;
        _actor = actor;
        _clock = clock;
        _enqueuePrint = enqueuePrint;
    }

    internal async Task<PreviewAdmission> PreviewAsync(StudentAccessReport report, CancellationToken ct)
    {
        var size = new PdfInputSize(report.Values.Length, report.Values.Sum(row => row.Sum(value => value.Length)));
        DocumentOutputService.CheckInputSize(size);
        PdfDocumentMetadata metadata = await CreateMetadataAsync(report, ct);
        var request = new PdfPreviewRequest(metadata, new StudentAccessPdfDocument(report, metadata), size);
        return await _preview.TryOpenPreviewAsync(request, ct);
    }

    internal async Task<bool> PrintAsync(StudentAccessReport report, CancellationToken ct)
    {
        ActorContext actor = _actor.Current;
        PdfDocumentMetadata metadata = await CreateMetadataAsync(report, ct);
        ct.ThrowIfCancellationRequested();
        var document = new FlowDocument
        {
            FlowDirection = FlowDirection.RightToLeft,
            FontFamily = FlowDocumentPrintHelper.ResolveDocumentFont(),
            FontSize = 10,
            PagePadding = new Thickness(24, 20, 24, report.PageNumbers ? 36 : 20),
            ColumnWidth = double.PositiveInfinity,
        };
        if (metadata.Branding is { } branding)
        {
            FlowDocumentBrandingBuilder.AddLetterhead(document, branding);
        }
        document.Blocks.Add(new Paragraph(new Run(report.Title))
        {
            FontSize = 16, FontWeight = FontWeights.Bold, TextAlignment = TextAlignment.Center,
        });
        foreach (string line in report.ContextLines())
        {
            document.Blocks.Add(new Paragraph(new Run(line)) { Margin = new Thickness(0), TextAlignment = TextAlignment.Center });
        }
        document.Blocks.Add(BuildPrintTable(report));
        bool accepted = _enqueuePrint is null
            ? await FlowDocumentPrintHelper.PrintWithDialogAsync(
                document,
                report.Title,
                metadata, orientation: PageOrientation.Portrait,
                preparePaginator: report.PageNumbers ? paginator => new NumberedPaginator(paginator) : null, ct: ct).ConfigureAwait(true)
            : _enqueuePrint(document, report.Title);
        if (!accepted)
        {
            return false;
        }

        await RecordAcceptedAsync(report, StudentAccessOutputEvent.PrintFormat, actor).ConfigureAwait(true);
        return true;
    }

    internal async Task<bool> ExportAsync(StudentAccessReport report, StudentAccessExportFormat format, CancellationToken ct)
    {
        (string extension, string filter) = format switch
        {
            StudentAccessExportFormat.Excel => (".xlsx", "Excel (*.xlsx)|*.xlsx"),
            StudentAccessExportFormat.Word => (".docx", "Word (*.docx)|*.docx"),
            _ => (".txt", "Text (*.txt)|*.txt"),
        };
        var dialog = new SaveFileDialog
        {
            FileName = report.Title,
            DefaultExt = extension,
            Filter = filter,
            AddExtension = true,
            OverwritePrompt = true,
        };
        if (dialog.ShowDialog() != true)
        {
            return false;
        }

        ActorContext actor = _actor.Current;
        PdfDocumentMetadata metadata = await CreateMetadataAsync(report, ct);
        byte[] data = await Task.Run(() => BuildExport(report, format, metadata.Branding), ct).ConfigureAwait(true);
        await File.WriteAllBytesAsync(dialog.FileName, data, ct).ConfigureAwait(true);
        await RecordAcceptedAsync(report, FormatToken(format), actor).ConfigureAwait(true);
        return true;
    }

    internal async Task<bool> CompleteExportAsync(
        StudentAccessReport report,
        StudentAccessExportFormat format,
        Stream destination,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ActorContext actor = _actor.Current;
        PdfDocumentMetadata metadata = await CreateMetadataAsync(report, ct).ConfigureAwait(true);
        byte[] data = await Task.Run(() => BuildExport(report, format, metadata.Branding), ct).ConfigureAwait(true);
        await destination.WriteAsync(data, ct).ConfigureAwait(true);
        await destination.FlushAsync(ct).ConfigureAwait(true);
        await RecordAcceptedAsync(report, FormatToken(format), actor).ConfigureAwait(true);
        return true;
    }

    private async Task RecordAcceptedAsync(
        StudentAccessReport report,
        string format,
        ActorContext actor)
    {
        IReadOnlyList<StudentAccessOutputEvent> events = StudentAccessOutputPlanner.Plan(
            report.Scopes,
            format,
            actor.UserId,
            _clock.GetUtcNow().UtcDateTime);
        // The channel has accepted the output, even if the user has since cancelled the UI operation.
        await _outputAudit.RecordAcceptedAsync(events, CancellationToken.None).ConfigureAwait(true);
    }

    private static string FormatToken(StudentAccessExportFormat format) => format switch
    {
        StudentAccessExportFormat.Excel => StudentAccessOutputEvent.ExcelFormat,
        StudentAccessExportFormat.Word => StudentAccessOutputEvent.WordFormat,
        StudentAccessExportFormat.Text => StudentAccessOutputEvent.TextFormat,
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };

    private async Task<PdfDocumentMetadata> CreateMetadataAsync(StudentAccessReport report, CancellationToken ct)
    {
        SchoolIdentity identity = await _identityStore.GetAsync(ct);
        return new PdfDocumentMetadata
        {
            Kind = "student-access-codes",
            Title = report.Title,
            Context = string.Join("   |   ", new[] { report.ScopeText, report.Statistics }.Where(value => value.Length > 0)),
            SchoolYear = report.SchoolYear,
            CapturedAt = report.CapturedAt,
            SuggestedFileName = report.Title + ".pdf",
            ShowCaptureDate = report.PrintDate,
            ShowPageNumbers = report.PageNumbers,
            Branding = DocumentBrandingSnapshot.FromIdentity(identity, documentSchoolYear: report.SchoolYear),
            ShowSeal = false,
        };
    }

    internal static byte[] BuildExport(
        StudentAccessReport report, StudentAccessExportFormat format, DocumentBrandingSnapshot? branding = null)
    {
        using var stream = new MemoryStream();
        switch (format)
        {
            case StudentAccessExportFormat.Excel:
                WriteExcel(stream, report, branding);
                break;
            case StudentAccessExportFormat.Word:
                WriteWord(stream, report, branding);
                break;
            default:
                using (var writer = new StreamWriter(stream, new UTF8Encoding(true), leaveOpen: true))
                {
                    writer.WriteLine(report.Title);
                    foreach (string line in ExportContext(report, branding))
                    {
                        writer.WriteLine(line);
                    }
                    writer.WriteLine();
                    if (!report.Cards)
                    {
                        writer.WriteLine(string.Join('\t', StudentAccessReport.Headers));
                    }
                    foreach (string[] row in report.Values)
                    {
                        writer.WriteLine(report.Cards
                            ? string.Join(Environment.NewLine, StudentAccessReport.CardLines(row)) + Environment.NewLine
                            : string.Join('\t', row.Select(TsvCell)));
                    }
                }
                break;
        }
        return stream.ToArray();
    }

    private static IEnumerable<string> ExportContext(StudentAccessReport report, DocumentBrandingSnapshot? branding)
    {
        if (branding is not null)
        {
            foreach (string line in new[] { branding.Academy, branding.Directorate, branding.SchoolName })
            {
                if (!string.IsNullOrWhiteSpace(line))
                {
                    yield return line;
                }
            }

            // T28: the non-production mark (training/trial/demo) must stay visible
            // on every exported format, next to the school identity lines.
            if (!string.IsNullOrWhiteSpace(branding.TenantMark))
            {
                yield return branding.TenantMark.Trim();
            }

            if (!string.IsNullOrWhiteSpace(branding.Commune))
            {
                yield return branding.Commune;
            }
        }
        foreach (string line in report.ContextLines())
        {
            yield return line;
        }
    }

    private static string TsvCell(string value)
    {
        if (value.IndexOfAny(['\t', '\r', '\n', '"']) < 0)
        {
            return value;
        }

        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    private static void WriteExcel(Stream stream, StudentAccessReport report, DocumentBrandingSnapshot? branding)
    {
        using var workbook = new XLWorkbook();
        IXLWorksheet sheet = workbook.AddWorksheet(report.Cards ? "البطاقات" : "لائحة التلاميذ");
        sheet.RightToLeft = true;
        sheet.Cell(1, 1).Value = report.Title;
        sheet.Cell(1, 1).Style.Font.Bold = true;
        int rowNumber = 2;
        foreach (string line in ExportContext(report, branding))
        {
            sheet.Cell(rowNumber++, 1).Value = line;
        }
        rowNumber++;
        if (report.Cards)
        {
            sheet.Column(1).Width = 57;
            sheet.Column(2).Width = 57;
            foreach (string[][] pair in report.Values.Chunk(2))
            {
                for (int column = 0; column < pair.Length; column++)
                {
                    string[] lines = StudentAccessReport.CardLines(pair[column]);
                    for (int line = 0; line < lines.Length; line++)
                    {
                        sheet.Cell(rowNumber + line, column + 1).Value = lines[line];
                    }
                    sheet.Range(rowNumber, column + 1, rowNumber + lines.Length - 1, column + 1)
                        .Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
                    if (report.PhotoFor(pair[column]) is { } photo)
                    {
                        using var picture = new MemoryStream(photo, writable: false);
                        sheet.AddPicture(picture).MoveTo(sheet.Cell(rowNumber, column + 1), 282, 2).WithSize(45, 55);
                    }
                }
                rowNumber += 5;
            }
        }
        else
        {
            int header = rowNumber++;
            WriteRow(sheet, header, StudentAccessReport.Headers);
            sheet.Range(header, 1, header, StudentAccessReport.Headers.Length).Style.Font.Bold = true;
            foreach (string[] row in report.Values)
            {
                WriteRow(sheet, rowNumber++, row);
            }
            sheet.Columns(1, StudentAccessReport.Headers.Length).AdjustToContents(header, rowNumber - 1);
            sheet.SheetView.FreezeRows(header);
            sheet.Range(header, 1, rowNumber - 1, StudentAccessReport.Headers.Length).SetAutoFilter();
            sheet.PageSetup.SetRowsToRepeatAtTop(header, header);
        }
        sheet.PageSetup.PagesWide = 1;
        if (report.PageNumbers)
        {
            sheet.PageSetup.Footer.Center.AddText(XLHFPredefinedText.PageNumber);
        }
        workbook.SaveAs(stream);
    }

    private static void WriteRow(IXLWorksheet sheet, int row, string[] values)
    {
        for (int column = 0; column < values.Length; column++)
        {
            sheet.Cell(row, column + 1).Value = values[column];
        }
    }

    private static void WriteWord(Stream stream, StudentAccessReport report, DocumentBrandingSnapshot? branding)
    {
        using var document = WordprocessingDocument.Create(stream, DocumentFormat.OpenXml.WordprocessingDocumentType.Document);
        MainDocumentPart part = document.AddMainDocumentPart();
        var body = new W.Body(WordParagraph(report.Title));
        foreach (string line in ExportContext(report, branding))
        {
            body.Append(WordParagraph(line));
        }
        var table = new W.Table(new W.TableProperties(
            new W.BiDiVisual(),
            new W.TableWidth { Width = "5000", Type = W.TableWidthUnitValues.Pct },
            new W.TableBorders(
                new W.TopBorder { Val = W.BorderValues.Single }, new W.LeftBorder { Val = W.BorderValues.Single },
                new W.BottomBorder { Val = W.BorderValues.Single }, new W.RightBorder { Val = W.BorderValues.Single },
                new W.InsideHorizontalBorder { Val = W.BorderValues.Single }, new W.InsideVerticalBorder { Val = W.BorderValues.Single })));
        int[] columns = report.ListColumns;
        table.Append(report.Cards
            ? new W.TableGrid(new W.GridColumn { Width = "5000" }, new W.GridColumn { Width = "5000" })
            : new W.TableGrid(columns.Select(column => new W.GridColumn
            {
                Width = column switch { 0 => "450", 4 or 8 => "2000", 5 or 7 => "800", _ => "1100" },
            })));
        if (report.Cards)
        {
            uint nextDrawingId = 1;
            foreach (string[][] pair in report.Values.Chunk(2))
            {
                var row = new W.TableRow(new W.TableRowProperties(new W.CantSplit()));
                foreach (string[] student in pair)
                {
                    var cell = new W.TableCell(StudentAccessReport.CardLines(student).Select(WordParagraph));
                    if (report.PhotoFor(student) is { } photo)
                    {
                        cell.InsertAt(WordPhoto(part, photo, nextDrawingId++), 0);
                    }
                    row.Append(cell);
                }
                if (pair.Length == 1)
                {
                    row.Append(new W.TableCell(new W.Paragraph()));
                }
                table.Append(row);
            }
        }
        else
        {
            var header = new W.TableRow(new W.TableRowProperties(new W.TableHeader()));
            header.Append(columns.Select(column => new W.TableCell(WordParagraph(StudentAccessReport.Headers[column]))));
            table.Append(header);
            foreach (string[] row in report.Values)
            {
                table.Append(new W.TableRow(columns.Select(column => new W.TableCell(WordParagraph(row[column])))));
            }
        }
        body.Append(table);
        if (report.PageNumbers)
        {
            FooterPart footer = part.AddNewPart<FooterPart>();
            footer.Footer = new W.Footer(new W.Paragraph(
                new W.ParagraphProperties(new W.Justification { Val = W.JustificationValues.Center }),
                new W.SimpleField { Instruction = "PAGE" }));
            body.Append(new W.SectionProperties(new W.FooterReference
            {
                Id = part.GetIdOfPart(footer),
                Type = W.HeaderFooterValues.Default,
            }));
        }
        part.Document = new W.Document(body);
    }

    private static W.Paragraph WordParagraph(string value) => new(
        new W.ParagraphProperties(new W.BiDi()),
        new W.Run(new W.Text(value) { Space = DocumentFormat.OpenXml.SpaceProcessingModeValues.Preserve }));

    private static W.Paragraph WordPhoto(MainDocumentPart part, byte[] photo, uint drawingId)
    {
        using var input = new MemoryStream(photo, writable: false);
        var image = part.AddImagePart(ImagePartType.Png);
        image.FeedData(input);
        const long photoSize = 480_000L;
        var picture = new PIC.Picture(
            new PIC.NonVisualPictureProperties(
                new PIC.NonVisualDrawingProperties { Id = drawingId, Name = "Student photo" },
                new PIC.NonVisualPictureDrawingProperties()),
            new PIC.BlipFill(new A.Blip { Embed = part.GetIdOfPart(image) }, new A.Stretch(new A.FillRectangle())),
            new PIC.ShapeProperties(
                new A.Transform2D(new A.Offset { X = 0, Y = 0 }, new A.Extents { Cx = photoSize, Cy = photoSize }),
                new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle }));
        var inline = new DW.Inline(
            new DW.Extent { Cx = photoSize, Cy = photoSize },
            new DW.DocProperties { Id = drawingId, Name = "Student photo" },
            new A.Graphic(new A.GraphicData(picture) { Uri = "http://schemas.openxmlformats.org/drawingml/2006/picture" }));
        return new W.Paragraph(new W.Run(new W.Drawing(inline)));
    }

    private static Table BuildPrintTable(StudentAccessReport report)
    {
        var table = new Table { CellSpacing = report.Cards ? 8 : 0 };
        var rows = new TableRowGroup();
        table.RowGroups.Add(rows);
        if (report.Cards)
        {
            table.Columns.Add(new TableColumn());
            table.Columns.Add(new TableColumn());
            foreach (string[][] pair in report.Values.Chunk(2))
            {
                var row = new TableRow();
                foreach (string[] entry in pair)
                {
                    var cell = new TableCell { BorderBrush = Brushes.Black, BorderThickness = new Thickness(1), Padding = new Thickness(8) };
                    if (report.PhotoFor(entry) is { } photo && FlowDocumentBrandingBuilder.TryDecodeFrozenBitmap(photo) is { } bitmap)
                    {
                        var image = new WpfImage { Source = bitmap, Width = 42, Height = 48, Stretch = Stretch.Uniform };
                        cell.Blocks.Add(new BlockUIContainer(image));
                    }
                    foreach (string line in StudentAccessReport.CardLines(entry))
                    {
                        cell.Blocks.Add(new Paragraph(new Run(line)) { Margin = new Thickness(0) });
                    }
                    row.Cells.Add(cell);
                }
                rows.Rows.Add(row);
            }
        }
        else
        {
            int[] columns = report.ListColumns;
            foreach (int column in columns)
            {
                table.Columns.Add(new TableColumn
                {
                    Width = new GridLength(column switch { 0 => 0.5, 4 or 8 => 2.3, 5 or 7 => 0.8, _ => 1.3 }, GridUnitType.Star),
                });
            }
            rows.Rows.Add(PrintRow(StudentAccessReport.Headers, columns, isHeading: true));
            foreach (string[] row in report.Values)
            {
                rows.Rows.Add(PrintRow(row, columns, isHeading: false));
            }
        }
        return table;
    }

    private static TableRow PrintRow(string[] values, int[] columns, bool isHeading)
    {
        var row = new TableRow();
        foreach (int column in columns)
        {
            var text = new Paragraph(new Run(values[column])) { Margin = new Thickness(0) };
            if (!isHeading && column is 0 or 1 or 6 or 7 or 8 or 9)
            {
                text.FlowDirection = FlowDirection.LeftToRight;
            }
            row.Cells.Add(new TableCell(text)
            {
                BorderBrush = Brushes.Gray,
                BorderThickness = new Thickness(0.5),
                Padding = new Thickness(3),
                FontWeight = isHeading ? FontWeights.Bold : FontWeights.Normal,
            });
        }
        return row;
    }

    private sealed class NumberedPaginator : DocumentPaginator
    {
        private readonly DocumentPaginator _inner;

        public NumberedPaginator(DocumentPaginator inner)
        {
            _inner = inner;
            _inner.ComputePageCount();
        }

        public override bool IsPageCountValid => _inner.IsPageCountValid;
        public override int PageCount => _inner.PageCount;
        public override Size PageSize { get => _inner.PageSize; set => _inner.PageSize = value; }
        public override IDocumentPaginatorSource Source => _inner.Source;

        public override DocumentPage GetPage(int pageNumber)
        {
            DocumentPage page = _inner.GetPage(pageNumber);
            if (page.Visual is null)
            {
                return page;
            }
            var visual = new DrawingVisual();
            using (DrawingContext drawing = visual.RenderOpen())
            {
                drawing.DrawRectangle(new VisualBrush(page.Visual) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top },
                    null, new Rect(page.Size));
                var number = new FormattedText($"{pageNumber + 1} / {PageCount}", CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight, new Typeface("Segoe UI"), 10, Brushes.Black, 1);
                drawing.DrawText(number, new Point((page.Size.Width - number.Width) / 2, page.Size.Height - 21));
            }
            return new DocumentPage(visual, page.Size, page.BleedBox, page.ContentBox);
        }
    }
}
