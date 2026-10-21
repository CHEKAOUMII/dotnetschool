// Task 17 page contracts: the reports page validates required fields
// fail-closed before rendering, through a guarded command.
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Reports;
using Pencil2.Infrastructure.Reporting;
using Xunit;

namespace Pencil2.App.Tests.Reports;

public sealed class ReportsViewModelTests
{
    private sealed class FakeReportRenderer : IReportRenderer
    {
        public List<ReportData> Rendered { get; } = [];
        public bool ThrowOnRender { get; set; }

        public Task<byte[]> RenderPdfAsync(ReportData data, CancellationToken ct = default)
        {
            if (ThrowOnRender)
            {
                throw new InvalidOperationException("renderer down");
            }

            Rendered.Add(data);
            return Task.FromResult<byte[]>([0x25, 0x50, 0x44, 0x46]);
        }

        public Task<byte[]> RenderPreviewAsync(ReportData data, int maxPages, CancellationToken ct = default) =>
            throw new NotImplementedException();
    }

    private sealed class RecordingErrorSink : ICommandErrorSink
    {
        public List<Exception> Reported { get; } = [];

        public void Report(Exception exception) => Reported.Add(exception);
    }

    private static ReportsViewModel ViewModel(FakeReportRenderer renderer, RecordingErrorSink sink)
    {
        ReportsViewModel vm = new(renderer, sink)
        {
            SchoolYear = "2025/2026",
            CycleCode = "c-prim",
        };
        vm.Selected = vm.Definitions.Single(d => d.Id == "attendance-certificate");
        return vm;
    }

    [Fact]
    public async Task RenderCommandRendersWhenAllRequiredFieldsArePresent()
    {
        FakeReportRenderer renderer = new();
        RecordingErrorSink sink = new();
        ReportsViewModel vm = ViewModel(renderer, sink);
        vm.FieldValues["student"] = "M1";
        vm.FieldValues["schoolYear"] = "2025/2026";
        vm.FieldValues["level"] = "TC";
        Assert.True(vm.RenderCommand.CanExecute(null));

        await ((IAsyncRelayCommand)vm.RenderCommand).ExecuteAsync(null);

        Assert.Single(renderer.Rendered);
        Assert.Equal("Reports_Rendered", vm.StatusKey);
        Assert.NotNull(vm.LastPdf);
        Assert.False(vm.IsBusy);
        Assert.Empty(sink.Reported);
    }

    [Fact]
    public async Task RenderCommandFailsClosedWhenARequiredFieldIsMissing()
    {
        FakeReportRenderer renderer = new();
        ReportsViewModel vm = ViewModel(renderer, new RecordingErrorSink());
        vm.FieldValues["student"] = "M1";

        await ((IAsyncRelayCommand)vm.RenderCommand).ExecuteAsync(null);

        Assert.Empty(renderer.Rendered);
        Assert.Equal("Reports_MissingFields", vm.StatusKey);
        Assert.Null(vm.LastPdf);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task RenderCommandReportsRendererFailuresToTheErrorSink()
    {
        FakeReportRenderer renderer = new() { ThrowOnRender = true };
        RecordingErrorSink sink = new();
        ReportsViewModel vm = ViewModel(renderer, sink);
        vm.FieldValues["student"] = "M1";
        vm.FieldValues["schoolYear"] = "2025/2026";
        vm.FieldValues["level"] = "TC";

        await ((IAsyncRelayCommand)vm.RenderCommand).ExecuteAsync(null);

        Assert.Single(sink.Reported);
        Assert.IsType<InvalidOperationException>(sink.Reported[0]);
        Assert.False(vm.IsBusy);
    }
}
