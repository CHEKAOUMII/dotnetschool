using System.Text.Json;
using Pencil2.Contracts;
using Pencil2.Server.Monitoring;
using Pencil2.Server.Security;

namespace Pencil2.Server.Endpoints;

internal static class OfficeTelemetryEndpoint
{
    private const int MaxBytes = 12 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        PropertyNameCaseInsensitive = false,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.Strict,
        MaxDepth = 4
    };

    internal static bool Enabled(HttpContext context)
    {
        string? value = context.RequestServices.GetRequiredService<IConfiguration>()["Monitoring:OfficeTelemetryEnabled"];
        return value is null || (bool.TryParse(value, out bool enabled) && enabled);
    }

    internal static async Task<IResult> ReceiveAsync(HttpContext context, ServerRequestContextAccessor accessor,
        OfficeMetrics metrics, CancellationToken ct)
    {
        if (accessor.Current is not { } current) { return Results.Unauthorized(); }
        if (!Enabled(context)) { return Results.NotFound(); }
        var request = context.Request;
        if (!request.HasJsonContentType()
            || !Version.TryParse(request.Headers[Pencil2HttpHeaders.AppVersion].ToString(), out var version))
        {
            return Results.BadRequest();
        }

        // Bound chunked requests too, before allocating a deserialized sample array.
        if (request.ContentLength > MaxBytes) { return Results.StatusCode(413); }
        byte[] buffer = new byte[MaxBytes + 1];
        int length = await request.Body.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, ct)
            .ConfigureAwait(false);
        if (length > MaxBytes) { return Results.StatusCode(413); }
        OfficeReport? report;
        try { report = JsonSerializer.Deserialize<OfficeReport>(buffer.AsSpan(0, length), Json); }
        catch (JsonException) { return Results.BadRequest(); }
        if (report is null || report.Installation == Guid.Empty
            || report.Samples is not { Length: <= OfficeTelemetry.MaxSamples }
            || report.Samples.Any(s => s is null || !Enum.IsDefined(s.Screen) || !Enum.IsDefined(s.Metric)
                || s.DurationMs is < 0 or > OfficeTelemetry.MaxDurationMs))
        {
            return Results.BadRequest();
        }

        if (!QueueCountsAreValid(report.ImportQueue))
        {
            return Results.BadRequest();
        }

        metrics.Record(report, current.Session.TokenHash, version);
        return Results.NoContent();
    }

    private static bool QueueCountsAreValid(OfficeImportQueueCounts? queue)
    {
        if (queue is null) { return true; }
        long?[] counts =
        {
            queue.Pending, queue.Previewing, queue.AwaitingReview, queue.Blocked,
            queue.Uncertain, queue.Failed, queue.Committed, queue.Cancelled, queue.Skipped
        };
        return counts.All(count => count is null or >= 0 and <= OfficeTelemetry.MaxImportFiles)
            && counts.Sum() <= OfficeTelemetry.MaxImportFiles;
    }
}
