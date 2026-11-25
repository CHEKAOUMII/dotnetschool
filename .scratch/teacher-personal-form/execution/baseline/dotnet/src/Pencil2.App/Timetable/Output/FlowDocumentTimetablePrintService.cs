using System.Printing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using Pencil2.Application.SettingsMin;

namespace Pencil2.App.Timetable.Output;

public sealed class FlowDocumentTimetablePrintService(ISchoolIdentityStore? identityStore = null) : ITimetablePrintService
{
    public async Task<bool> PrintAsync(TimetablePrintRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();

        DocumentBrandingSnapshot? branding = request.Branding;
        if (branding is null && identityStore is not null)
        {
            SchoolIdentity identity = await identityStore.GetAsync(ct).ConfigureAwait(true);
            branding = DocumentBrandingSnapshot.FromIdentity(
                identity,
                documentSchoolYear: request.SchoolYear,
                showSeal: request.ShowSeal);
        }

        DateTimeOffset capturedAt = request.CapturedAt ?? TimeProvider.System.GetLocalNow();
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
            Branding = branding,
            CapturedAt = capturedAt,
        };
        FlowDocument initialDocument = TimetablePrintDocumentBuilder.BuildDocument(snapshot);
        Window preview = CreatePreview(snapshot, initialDocument.FontFamily);
        Window? owner = System.Windows.Application.Current?.MainWindow;
        if (owner is { IsVisible: true })
        {
            preview.Owner = owner;
        }

        ct.ThrowIfCancellationRequested();
        return preview.ShowDialog() == true;
    }

    private static Window CreatePreview(TimetablePrintRequest snapshot, System.Windows.Media.FontFamily fontFamily)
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
            preview.ClearValue(Control.FontFamilyProperty);
        }

        TimetablePrintRequest activeSnapshot = snapshot;
        TimetablePrintPaginator currentPaginator = BuildPaginator(activeSnapshot);

        DocumentViewer viewer = new() { Document = currentPaginator };
        Button print = new()
        {
            Content = "طباعة",
            Margin = new Thickness(8),
        };
        print.SetResourceReference(FrameworkElement.StyleProperty, "Ui.Button.Primary");
        print.Click += (_, _) => Print(preview, currentPaginator);
        CommandManager.AddPreviewExecutedHandler(preview, (_, e) =>
        {
            if (e.Command == ApplicationCommands.Print)
            {
                e.Handled = true;
                Print(preview, currentPaginator);
            }
        });

        StackPanel toolbar = new()
        {
            Orientation = Orientation.Horizontal,
            FlowDirection = FlowDirection.RightToLeft,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        toolbar.Children.Add(print);

        if (snapshot.Branding is { HasSeal: true })
        {
            CheckBox sealToggle = new()
            {
                Content = "إظهار طابع المؤسسة",
                IsChecked = snapshot.ShowSeal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 12, 0),
            };
            void UpdateSeal()
            {
                bool showSeal = sealToggle.IsChecked == true;
                activeSnapshot = activeSnapshot with
                {
                    ShowSeal = showSeal,
                    Branding = activeSnapshot.Branding?.WithSeal(showSeal),
                };
                currentPaginator = BuildPaginator(activeSnapshot);
                viewer.Document = currentPaginator;
            }
            sealToggle.Checked += (_, _) => UpdateSeal();
            sealToggle.Unchecked += (_, _) => UpdateSeal();
            toolbar.Children.Add(sealToggle);
        }

        DockPanel panel = new();
        DockPanel.SetDock(toolbar, Dock.Top);
        panel.Children.Add(toolbar);
        panel.Children.Add(viewer);
        preview.Content = panel;
        return preview;
    }

    private static TimetablePrintPaginator BuildPaginator(TimetablePrintRequest snapshot)
    {
        FlowDocument document = TimetablePrintDocumentBuilder.BuildDocument(snapshot);
        return new TimetablePrintPaginator(document, snapshot);
    }

    private static void Print(Window preview, TimetablePrintPaginator document)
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
        dialog.PrintDocument(document, "استعمال الزمن");
        preview.DialogResult = true;
    }
}

