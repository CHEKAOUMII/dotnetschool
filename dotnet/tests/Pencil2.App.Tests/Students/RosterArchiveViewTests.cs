using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Services;
using Pencil2.App.Students;
using Pencil2.App.Students.Views;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Students;
using Xunit;

namespace Pencil2.App.Tests.Students;

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class RosterArchiveViewTests
{
    [Fact]
    public Task ArchiveGridOpensTheSelectedRecordFromItsKeyboardBinding() => WpfTestApp.Run(async () =>
    {
        var archived = new RosterArchiveCandidate(7, RosterSubject.Student, "مريم القادري", "M7",
            "2026/2027", "secondary_collegial", new DateTime(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc), true);
        RosterArchiveCandidate? opened = null;
        using var browser = new RosterArchiveViewModel(_ => Task.FromResult(new RosterArchivePage(true, [archived])),
            (selected, _) =>
            {
                opened = selected;
                return Task.CompletedTask;
            }, new ResxLocalizer(), new RecordingErrorSink());
        var view = new RosterArchiveView { DataContext = browser };
        view.Measure(new Size(800, 600));
        view.Arrange(new Rect(0, 0, 800, 600));
        view.UpdateLayout();

        browser.IsShowingArchived = true;
        await browser.ReloadCommand.ExecutionTask!;
        await view.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
        var grid = Assert.IsType<DataGrid>(view.FindName("ArchiveGrid"));
        grid.SelectedItem = Assert.Single(browser.Rows);
        await view.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);

        Assert.Equal(FlowDirection.RightToLeft, view.FlowDirection);
        Assert.Equal("المؤرشف", new DataGridAutomationPeer(grid).GetName());
        KeyBinding open = Assert.Single(grid.InputBindings.OfType<KeyBinding>(), binding => binding.Key == Key.Enter);
        await Assert.IsAssignableFrom<IAsyncRelayCommand>(open.Command).ExecuteAsync(open.CommandParameter);
        Assert.Same(archived, opened);
    });
}
