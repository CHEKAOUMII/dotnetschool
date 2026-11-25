using System.Printing;
using System.Windows;
using System.Windows.Input;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Tests.TestSupport;
using Pencil2.App.Timetable.Output;
using Pencil2.Application.Timetable;
using Xunit;

namespace Pencil2.App.Tests.Timetable;

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class FlowDocumentTimetablePrintServiceTests
{
    [Fact]
    public async Task PreCancelledRequestDoesNotOpenPreview()
    {
        var request = new TimetablePrintRequest("2026", "cycle", false, TimetableOutputKind.Class, "class", new TimetableDocument(), []);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => new FlowDocumentTimetablePrintService().PrintAsync(request, cancellation.Token));
    }

    [Fact]
    public void PrintSystemFailureInsidePreviewRoutesToErrorSinkAndEscapeClosesWindow()
    {
        WpfTestApp.Run(() =>
        {
            var sink = new RecordingErrorSink();
            var service = new FlowDocumentTimetablePrintService(errorSink: sink);
            var request = new TimetablePrintRequest("2025/2026", "QUALIFIANT", false, TimetableOutputKind.Teacher, "T1", new TimetableDocument(), []);
            var doc = TimetablePrintDocumentBuilder.BuildDocument(request);

            Window preview = service.CreatePreview(
                request,
                doc.FontFamily,
                (_, _) => throw new PrintSystemException());

            try
            {
                service.ExecuteGuardedPrint(
                    preview,
                    new TimetablePrintPaginator(doc, request),
                    (_, _) => throw new PrintSystemException());

                Assert.Single(sink.Reported);
                Assert.IsType<PrintSystemException>(sink.Reported[0]);

                preview.ShowInTaskbar = false;
                preview.Show();
                preview.UpdateLayout();
                PresentationSource source = PresentationSource.FromVisual(preview)!;
                var escapeArgs = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Escape)
                {
                    RoutedEvent = UIElement.PreviewKeyDownEvent,
                };
                preview.RaiseEvent(escapeArgs);
                Assert.True(escapeArgs.Handled);
                Assert.False(preview.IsVisible);
            }
            finally
            {
                preview.Close();
            }
        });
    }
}

