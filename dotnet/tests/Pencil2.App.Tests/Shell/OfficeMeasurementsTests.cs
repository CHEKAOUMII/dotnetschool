using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using Pencil2.App.Services;
using Pencil2.Contracts;
using Xunit;

namespace Pencil2.App.Tests.Shell;

public sealed class OfficeMeasurementsTests
{
    [Fact]
    public void InstallationPersistsWithinOneLocalProfile()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            Guid id = OfficeMeasurements.InstallationId(directory.FullName);
            Assert.NotEqual(Guid.Empty, id);
            Assert.Equal(id, OfficeMeasurements.InstallationId(directory.FullName));
            Assert.NotEqual(id, OfficeMeasurements.InstallationId(Path.Combine(directory.FullName, "another")));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task FullQueueDropsOldestAndDeliveryFailureNeverReplaysTheBatch()
    {
        using var buffer = new OfficeMeasurements();
        Guid id = Guid.NewGuid();
        buffer.Record(OfficeScreen.StudentMovements, OfficeMetric.SaveFailed, 10);
        for (int i = 0; i < OfficeTelemetry.MaxSamples; i++)
        {
            buffer.Record(OfficeScreen.Grades, OfficeMetric.SaveUnconfirmed, int.MaxValue);
        }
        using var handler = new SyntheticChannel();
        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://localhost") };
        Assert.Equal(HttpStatusCode.ServiceUnavailable,
            await OfficeMeasurements.SendAsync(client, "synthetic", "1.0", buffer.Drain(id), CancellationToken.None));
        Assert.Equal(1, handler.Count);
        Assert.Equal(id, handler.Report?.Installation);
        Assert.Equal(OfficeTelemetry.MaxSamples, handler.Report!.Samples.Length);
        Assert.All(handler.Report.Samples, sample => Assert.Equal(
            new OfficeSample(OfficeScreen.Grades, OfficeMetric.SaveUnconfirmed, OfficeTelemetry.MaxDurationMs), sample));
        Assert.Empty(buffer.Drain(id).Samples);
    }

    [Fact]
    public void ImportQueueSnapshotReplacesWithoutAccumulatingAndClears()
    {
        using var buffer = new OfficeMeasurements();
        Guid id = Guid.NewGuid();

        buffer.RecordImportQueue(new OfficeImportQueueCounts(Pending: 2, AwaitingReview: 1));
        OfficeImportQueueCounts? first = buffer.Drain(id).ImportQueue;
        Assert.Equal(2, first?.Pending);
        Assert.Equal(1, first?.AwaitingReview);
        // The latest snapshot persists across drains until replaced or cleared.
        Assert.Equal(2, buffer.Drain(id).ImportQueue?.Pending);

        buffer.RecordImportQueue(new OfficeImportQueueCounts(Pending: 5));
        OfficeImportQueueCounts? replaced = buffer.Drain(id).ImportQueue;
        Assert.Equal(5, replaced?.Pending);
        Assert.Null(replaced?.AwaitingReview);

        buffer.ClearImportQueue();
        var cleared = buffer.Drain(id);
        Assert.Null(cleared.ImportQueue);
        Assert.DoesNotContain("importQueue", System.Text.Json.JsonSerializer.Serialize(cleared),
            StringComparison.OrdinalIgnoreCase);
    }

    private static readonly System.Text.Json.JsonSerializerOptions CaseInsensitiveJson =
        new() { PropertyNameCaseInsensitive = true };

    [Fact]
    public void LegacyReportWithoutQueueFieldStillDeserializes()
    {
        string json = $$"""{"Installation":"{{Guid.NewGuid()}}","Samples":[]}""";
        OfficeReport? report = System.Text.Json.JsonSerializer.Deserialize<OfficeReport>(
            json, CaseInsensitiveJson);
        Assert.NotNull(report);
        Assert.Null(report!.ImportQueue);
        Assert.Empty(report.Samples);
    }

    private sealed class SyntheticChannel : HttpMessageHandler
    {
        internal OfficeReport? Report { get; private set; }
        internal int Count { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Count++;
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal(OfficeTelemetry.Path, request.RequestUri!.PathAndQuery);
            Assert.Equal("synthetic", Assert.Single(request.Headers.GetValues(Pencil2HttpHeaders.SessionToken)));
            Assert.Equal("1.0", Assert.Single(request.Headers.GetValues(Pencil2HttpHeaders.AppVersion)));
            Assert.False(request.Headers.Contains(Pencil2HttpHeaders.OperationId));
            Report = await request.Content!.ReadFromJsonAsync<OfficeReport>(ct);
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        }
    }
}
