using System.Printing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;

namespace Pencil2.App.Timetable.Output;

public sealed class FlowDocumentTimetablePrintService : ITimetablePrintService
{
    public Task<bool> PrintAsync(TimetablePrintRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        TimetablePrintRequest snapshot = request with
        {
            Document = request.Document.Clone(),
            RedistributionRows = request.RedistributionRows.Select(row => row with
            {
                OriginalTeacherKeys = row.OriginalTeacherKeys.ToArray(),
                OriginalTeacherNames = row.OriginalTeacherNames.ToArray(),
                TimeChips = row.TimeChips.ToArray(),
                ActivityIds = row.ActivityIds.ToArray(),
            }).ToArray(),
        };
        FlowDocument document = TimetablePrintDocumentBuilder.BuildDocument(snapshot);
        Window preview = CreatePreview(new TimetablePrintPaginator(document, snapshot), document.FontFamily);
        Window? owner = System.Windows.Application.Current?.MainWindow;
        if (owner is { IsVisible: true })
        {
            preview.Owner = owner;
        }

        ct.ThrowIfCancellationRequested();
        return Task.FromResult(preview.ShowDialog() == true);
    }

    private static Window CreatePreview(IDocumentPaginatorSource document, System.Windows.Media.FontFamily fontFamily)
    {
        Window preview = new()
        {
            Title = "معاينة الطباعة",
            Width = 1100,
            Height = 800,
            FlowDirection = FlowDirection.RightToLeft,
            FontFamily = fontFamily,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        if (System.Windows.Application.Current?.TryFindResource("Ui.Window") is Style style)
        {
            preview.Style = style;
        }

        DocumentViewer viewer = new() { Document = document };
        Button print = new() { Content = "طباعة", Margin = new Thickness(8), Padding = new Thickness(20, 6, 20, 6), HorizontalAlignment = HorizontalAlignment.Right };
        print.Click += (_, _) => Print(preview, document);
        CommandManager.AddPreviewExecutedHandler(preview, (_, e) =>
        {
            if (e.Command == ApplicationCommands.Print)
            {
                e.Handled = true;
                Print(preview, document);
            }
        });
        DockPanel panel = new();
        DockPanel.SetDock(print, Dock.Top);
        panel.Children.Add(print);
        panel.Children.Add(viewer);
        preview.Content = panel;
        return preview;
    }

    private static void Print(Window preview, IDocumentPaginatorSource document)
    {
        PrintDialog dialog = new();
        dialog.PrintTicket ??= new PrintTicket();
        dialog.PrintTicket.PageMediaSize = new PageMediaSize(PageMediaSizeName.ISOA4);
        dialog.PrintTicket.PageOrientation = PageOrientation.Landscape;
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        dialog.PrintTicket.PageMediaSize = new PageMediaSize(PageMediaSizeName.ISOA4);
        dialog.PrintTicket.PageOrientation = PageOrientation.Landscape;
        dialog.PrintDocument(document.DocumentPaginator, "استعمال الزمن");
        preview.DialogResult = true;
    }
}

