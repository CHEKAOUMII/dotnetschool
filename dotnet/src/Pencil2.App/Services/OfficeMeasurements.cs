using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using Pencil2.Contracts;

namespace Pencil2.App.Services;

/// <summary>One bounded, disposable queue for the signed-in desktop. Never retries a school write.</summary>
internal sealed class OfficeMeasurements : IDisposable
{
    private readonly Queue<OfficeSample> samples = new();
    private readonly CancellationTokenSource lifetime = new();
    private OfficeImportQueueCounts? importQueue;

    internal static OfficeMeasurements Start(ServerPilotOptions options, Uri origin, string token,
        string version, string? schoolCode, Func<bool> isCurrent)
    {
        var sender = new OfficeMeasurements();
        CancellationToken ct = sender.lifetime.Token;
        _ = Task.Run(() => sender.RunAsync(options, origin, token, version, schoolCode, isCurrent, ct), ct);
        return sender;
    }

    internal void Record(OfficeScreen screen, OfficeMetric metric, int durationMs) =>
        Add(new(screen, metric, Math.Clamp(durationMs, 0, OfficeTelemetry.MaxDurationMs)));

    internal static int ElapsedMs(TimeProvider clock, long startedAt) =>
        (int)Math.Clamp(clock.GetElapsedTime(startedAt).TotalMilliseconds, 0, OfficeTelemetry.MaxDurationMs);

    internal void Add(OfficeSample sample)
    {
        lock (samples)
        {
            if (samples.Count == OfficeTelemetry.MaxSamples) { samples.Dequeue(); }
            samples.Enqueue(sample);
        }
    }

    /// <summary>
    /// Replaces the latest import-queue snapshot (never accumulates). Passing null
    /// clears it when the queue ends. A missing field also keeps idle reports
    /// compatible with servers that only accept the original report.
    /// </summary>
    internal void RecordImportQueue(OfficeImportQueueCounts? counts)
    {
        lock (samples)
        {
            importQueue = counts;
        }
    }

    internal void ClearImportQueue() => RecordImportQueue(null);

    internal OfficeReport Drain(Guid installation)
    {
        lock (samples)
        {
            var report = new OfficeReport(installation, samples.ToArray())
            {
                ImportQueue = importQueue
            };
            samples.Clear();
            return report;
        }
    }

    private async Task RunAsync(ServerPilotOptions options, Uri origin, string token, string version,
        string? schoolCode, Func<bool> isCurrent, CancellationToken ct)
    {
        try
        {
            Guid id = InstallationId(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pencil2"));
            using var http = PilotTransport.CreateHttpClient(options, origin, TimeSpan.FromSeconds(5));
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
            bool includeQueue = true;
            do
            {
                if (!isCurrent() || ct.IsCancellationRequested) { return; }
                try
                {
                    var report = Drain(id);
                    if (!includeQueue) { report = report with { ImportQueue = null }; }
                    var status = await SendAsync(http, token, version, report, schoolCode, ct).ConfigureAwait(false);
                    // Older servers reject unknown fields. Switch at the next heartbeat without replaying this batch.
                    if (report.ImportQueue is not null && status == HttpStatusCode.BadRequest) { includeQueue = false; }
                    if (status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                        or HttpStatusCode.NotFound or HttpStatusCode.UpgradeRequired) { return; }
                }
                catch (HttpRequestException) { }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            } while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or UnauthorizedAccessException
            or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            // An unavailable local profile or a closing session disables only telemetry.
        }
    }

    internal static Task<HttpStatusCode> SendAsync(HttpClient http, string token, string version,
        OfficeReport report, CancellationToken ct) => SendAsync(http, token, version, report, null, ct);

    internal static async Task<HttpStatusCode> SendAsync(HttpClient http, string token, string version,
        OfficeReport report, string? schoolCode, CancellationToken ct)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, OfficeTelemetry.Path);
        message.Headers.Add(Pencil2HttpHeaders.SessionToken, token);
        message.Headers.Add(Pencil2HttpHeaders.AppVersion, version);
        if (!string.IsNullOrWhiteSpace(schoolCode))
        {
            message.Headers.Add(Pencil2HttpHeaders.SchoolCode, schoolCode);
        }
        message.Content = JsonContent.Create(report);
        using var response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);
        return response.StatusCode;
    }

    internal static Guid InstallationId(string directory)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "office.id");
        if (!File.Exists(path))
        {
            string temporary = Path.Combine(directory, Path.GetRandomFileName());
            try
            {
                File.WriteAllText(temporary, Guid.NewGuid().ToString("N"));
                try { File.Move(temporary, path); }
                catch (IOException) when (File.Exists(path)) { }
            }
            finally { File.Delete(temporary); }
        }
        if (new FileInfo(path).Length == 32 && Guid.TryParseExact(File.ReadAllText(path), "N", out Guid id)
            && id != Guid.Empty) { return id; }
        throw new IOException("Invalid local office identifier.");
    }

    public void Dispose()
    {
        lifetime.Cancel();
        lifetime.Dispose();
    }
}
