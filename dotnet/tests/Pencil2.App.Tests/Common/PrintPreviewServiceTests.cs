using Pencil2.App.Common;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Services;
using Pencil2.Application.SettingsMin;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Infrastructure.Reporting;
using Xunit;

namespace Pencil2.App.Tests.Common;

public sealed class PrintPreviewServiceTests
{
    private sealed class StubRenderer : IReportRenderer
    {
        public ReportData? LastData { get; private set; }

        public Task<byte[]> RenderPdfAsync(ReportData data, CancellationToken ct = default)
        {
            LastData = data;
            return Task.FromResult(new byte[] { 0x25, 0x50, 0x44, 0x46 });
        }

        public Task<byte[]> RenderPreviewAsync(ReportData data, int maxPages, CancellationToken ct = default)
        {
            LastData = data;
            return Task.FromResult(new byte[] { 0x25, 0x50 });
        }
    }

    private sealed class StubIdentity : ISchoolIdentityStore
    {
        public Task<SchoolIdentity> GetAsync(CancellationToken ct = default) =>
            Task.FromResult(SchoolIdentity.Defaults);

        public Task SaveAsync(SchoolIdentity identity, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class ThrowingRenderer : IReportRenderer
    {
        public Task<byte[]> RenderPdfAsync(ReportData data, CancellationToken ct = default) =>
            throw new InvalidOperationException("renderer down");

        public Task<byte[]> RenderPreviewAsync(ReportData data, int maxPages, CancellationToken ct = default) =>
            throw new InvalidOperationException("renderer down");
    }

    private static PrintPreviewRequest Request(int rows = 2) => new(
        "students-list-print",
        "Print_StudentsList",
        Enumerable.Range(1, rows)
            .Select(i => (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?> { ["name"] = "n" + i })
            .ToList(),
        "2025/2026",
        new DateTime(2026, 10, 11, 12, 0, 0, DateTimeKind.Utc),
        IncludeSignature: true);

    [Fact]
    public void BuildReportDataCarriesLetterheadCountYearAndSignature()
    {
        ReportData data = PrintPreviewService.BuildReportData(Request(), SchoolIdentity.Defaults);

        Assert.Equal("students-list-print", data.ReportId);
        Assert.Equal("2025/2026", data.SchoolYear);
        Assert.Equal(2, data.Fields["rowCount"]);
        Assert.Equal("2025/2026", data.Fields["schoolYear"]);
        Assert.Equal(true, data.Fields["includeSignature"]);
        Assert.Equal(SchoolIdentity.Defaults.Ministry, data.Fields["ministry"]);
        Assert.Equal(SchoolIdentity.Defaults.DirectorTitle, data.Fields["directorTitle"]);
        Assert.Equal(Request().GeneratedAt, data.Fields["generatedAt"]);
    }

    [Fact]
    public void BuildReportDataMergesExtraFields()
    {
        ReportData data = PrintPreviewService.BuildReportData(
            Request() with { ExtraFields = new Dictionary<string, object?> { ["groupBy"] = "specialty" } },
            SchoolIdentity.Defaults);

        Assert.Equal("specialty", data.Fields["groupBy"]);
    }

    [Fact]
    public void BuildReportDataDoesNotAllowExtraFieldsToOverrideSchoolYear()
    {
        ReportData data = PrintPreviewService.BuildReportData(
            Request() with
            {
                ExtraFields = new Dictionary<string, object?>
                {
                    ["groupBy"] = "specialty",
                    ["schoolYear"] = "1999/2000",
                    ["SchoolYear"] = "1999/2000",
                },
            },
            SchoolIdentity.Defaults);

        Assert.Equal("2025/2026", data.SchoolYear);
        Assert.Equal("2025/2026", data.Fields["schoolYear"]);
        Assert.Equal("specialty", data.Fields["groupBy"]);
    }

    [Fact]
    public async Task PreviewRejectsEmptyRowsWithoutRendering()
    {
        var renderer = new StubRenderer();
        var service = new PrintPreviewService(renderer, new StubIdentity(), new RecordingErrorSink());

        PrintPreviewOutcome outcome = await service.PreviewAsync(Request(0));

        Assert.False(outcome.Ok);
        Assert.Equal(PrintPreviewService.EmptyRowsError, outcome.Error);
        Assert.Null(renderer.LastData);
    }

    [Fact]
    public async Task PreviewRendersThroughTheRenderer()
    {
        var renderer = new StubRenderer();
        var service = new PrintPreviewService(renderer, new StubIdentity(), new RecordingErrorSink());

        PrintPreviewOutcome outcome = await service.PreviewAsync(Request());

        Assert.True(outcome.Ok);
        Assert.NotNull(outcome.Pdf);
        Assert.NotNull(renderer.LastData);
        Assert.Equal(2, renderer.LastData!.Fields["rowCount"]);
    }

    [Fact]
    public async Task FailuresReturnOutcomeInsteadOfThrowing()
    {
        var service = new PrintPreviewService(
            new ThrowingRenderer(), new StubIdentity(), new RecordingErrorSink());

        PrintPreviewOutcome outcome = await service.PreviewAsync(Request());

        Assert.False(outcome.Ok);
        Assert.NotNull(outcome.Error);
    }

    [Fact]
    public async Task DirectAndWrappedCancellationsReturnCancelledOutcomeWithoutErrorText()
    {
        var sink = new CommandErrorSink(new WpfMessageService(new ResxLocalizer()), new ResxLocalizer());

        // 1. Pre-cancelled token
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var service1 = new PrintPreviewService(new StubRenderer(), new StubIdentity(), sink);
        PrintPreviewOutcome directCancel = await service1.PreviewAsync(Request(), cts.Token);
        Assert.False(directCancel.Ok);
        Assert.True(directCancel.IsCancelled);
        Assert.Null(directCancel.Error);

        // 2. Renderer throwing AggregateException wrapping OperationCanceledException
        var service2 = new PrintPreviewService(new AggregateCancellingRenderer(), new StubIdentity(), sink);
        PrintPreviewOutcome wrappedPreviewCancel = await service2.PreviewAsync(Request());
        Assert.False(wrappedPreviewCancel.Ok);
        Assert.True(wrappedPreviewCancel.IsCancelled);
        Assert.Null(wrappedPreviewCancel.Error);

        PrintPreviewOutcome wrappedExportCancel = await service2.ExportPdfAsync(Request());
        Assert.False(wrappedExportCancel.Ok);
        Assert.True(wrappedExportCancel.IsCancelled);
        Assert.Null(wrappedExportCancel.Error);
    }

    private sealed class AggregateCancellingRenderer : IReportRenderer
    {
        public Task<byte[]> RenderPdfAsync(ReportData data, CancellationToken ct = default) =>
            throw new AggregateException(new OperationCanceledException());

        public Task<byte[]> RenderPreviewAsync(ReportData data, int maxPages, CancellationToken ct = default) =>
            throw new AggregateException(new OperationCanceledException());
    }
}
