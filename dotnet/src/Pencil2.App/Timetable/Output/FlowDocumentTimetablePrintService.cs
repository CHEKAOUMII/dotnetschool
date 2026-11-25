using System.Printing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Services;
using Pencil2.Application.SettingsMin;
using Pencil2.UI.Controls;

namespace Pencil2.App.Timetable.Output;

public sealed class FlowDocumentTimetablePrintService(
    ISchoolIdentityStore? identityStore = null,
    ICommandErrorSink? errorSink = null,
    ILocalizer? localizer = null) : ITimetablePrintService
{
    public Task<bool> PrintAsync(TimetablePrintRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        return PrintAsync(
            TimetablePdfSnapshot.Capture(
                request,
                request.CapturedAt ?? TimeProvider.System.GetLocalNow()),
            ct);
    }

    public async Task<bool> PrintAsync(TimetablePdfSnapshot snapshot, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ct.ThrowIfCancellationRequested();

        TimetablePdfSnapshot activeSnapshot = snapshot;
        if (snapshot.Branding is null && identityStore is not null)
        {
            SchoolIdentity identity = await identityStore.GetAsync(ct).ConfigureAwait(true);
            ct.ThrowIfCancellationRequested();
            activeSnapshot = snapshot with
            {
                Branding = DocumentBrandingSnapshot.FromIdentity(
                    identity,
                    documentSchoolYear: snapshot.DocumentSchoolYear,
                    showSeal: snapshot.ShowSeal),
            };
        }

        FlowDocument initialDocument = TimetablePrintDocumentBuilder.BuildDocument(activeSnapshot);
        Window preview = CreatePreview(activeSnapshot, initialDocument.FontFamily, prebuiltDocument: initialDocument);
        Window? owner = System.Windows.Application.Current?.MainWindow;
        if (owner is { IsVisible: true })
        {
            preview.Owner = owner;
        }

        ct.ThrowIfCancellationRequested();
        return preview.ShowDialog() == true;
    }

    internal Window CreatePreview(
        TimetablePrintRequest snapshot,
        System.Windows.Media.FontFamily fontFamily,
        Action<Window, TimetablePrintPaginator>? printOverride = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return CreatePreview(
            TimetablePdfSnapshot.Capture(
                snapshot,
                snapshot.CapturedAt ?? TimeProvider.System.GetLocalNow()),
            fontFamily,
            printOverride);
    }

    internal Window CreatePreview(
        TimetablePdfSnapshot snapshot,
        System.Windows.Media.FontFamily fontFamily,
        Action<Window, TimetablePrintPaginator>? printOverride = null,
        FlowDocument? prebuiltDocument = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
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

        preview.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                preview.Close();
            }
        };

        TimetablePdfSnapshot activeSnapshot = snapshot;
        FlowDocument currentDocument = prebuiltDocument ?? TimetablePrintDocumentBuilder.BuildDocument(activeSnapshot);
        TimetablePrintPaginator currentPaginator = new(currentDocument, activeSnapshot);

        FlowDocumentScrollViewer viewer = new() { Document = currentDocument };
        Button print = new()
        {
            Content = "طباعة",
            Margin = new Thickness(8),
        };
        print.SetResourceReference(FrameworkElement.StyleProperty, "Ui.Button.Primary");
        print.Click += (_, _) => ExecuteGuardedPrint(preview, currentPaginator, printOverride);
        CommandManager.AddPreviewExecutedHandler(preview, (_, e) =>
        {
            if (e.Command == ApplicationCommands.Print)
            {
                e.Handled = true;
                ExecuteGuardedPrint(preview, currentPaginator, printOverride);
            }
        });

        StackPanel toolbar = new()
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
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
                currentDocument = TimetablePrintDocumentBuilder.BuildDocument(activeSnapshot);
                currentPaginator = new TimetablePrintPaginator(currentDocument, activeSnapshot);
                viewer.Document = currentDocument;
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

    internal void ExecuteGuardedPrint(
        Window preview,
        TimetablePrintPaginator paginator,
        Action<Window, TimetablePrintPaginator>? printOverride = null)
    {
        try
        {
            (printOverride ?? Print)(preview, paginator);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!preview.IsVisible && errorSink is not null)
            {
                errorSink.Report(ex);
                return;
            }

            ILocalizer resolvedLocalizer = localizer ?? new ResxLocalizer();
            UserError userError = errorSink is not null
                ? errorSink.Describe(ex)
                : ErrorPresenter.Present(ex, resolvedLocalizer, Serilog.Log.Logger, CommandErrorSink.NewErrorId);
            if (userError.Kind == ErrorKind.Cancelled)
            {
                return;
            }

            if (preview.IsVisible)
            {
                DialogWindow dialog = new()
                {
                    Owner = preview,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner,
                };
                dialog.Configure(
                    title: resolvedLocalizer.GetString(KnownFailureKeys.DialogErrorTitle),
                    message: userError.Message,
                    detail: null,
                    severity: userError.Severity == MessageSeverity.Warning ? DialogSeverity.Warning : DialogSeverity.Danger,
                    wide: false,
                    buttons: [new DialogButton("إغلاق", Primary: true, IsDefault: true, IsCancel: true)]);
                dialog.ShowDialog();
            }
        }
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

