using Pencil2.App.Timetable.Output;
using Pencil2.Application.Timetable;
using Xunit;

namespace Pencil2.App.Tests.Timetable;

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
}

