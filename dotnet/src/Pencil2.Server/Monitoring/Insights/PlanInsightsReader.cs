using System.Data.Common;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Server.Monitoring;

internal sealed record PlanSummary(string Name, int SeqScans, int IndexScans, double TotalCost);

// These fixed examples describe common access patterns. Never explain text from
// a request or pg_stat_statements, or send the plan (which can contain values) to the client.
internal sealed class PlanInsightsReader(TimeProvider clock, IDbContextFactory<Pencil2DbContext>? dbFactory = null) : IDisposable
{
    private static readonly (string Name, string Sql)[] Examples =
    [
        ("غياب اليوم", "EXPLAIN (FORMAT JSON) SELECT student_id FROM public.absence_days WHERE absence_date = CURRENT_DATE AND deleted_at IS NULL"),
        ("البحث برمز التلميذ", "EXPLAIN (FORMAT JSON) SELECT id FROM public.students WHERE code = 'MONITOR_EXAMPLE'"),
        ("نقط تلميذ", "EXPLAIN (FORMAT JSON) SELECT subject, grade FROM public.grades WHERE student_code = 'MONITOR_EXAMPLE'")
    ];

    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateTimeOffset _expires;
    private List<PlanSummary>? _cached;

    public void Dispose() => _gate.Dispose();

    public async Task<IReadOnlyList<PlanSummary>?> ReadAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (dbFactory is null) { return null; }
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (clock.GetUtcNow() < _expires) { return _cached; }
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(2));
            var summaries = new List<PlanSummary>(Examples.Length);
            try
            {
                await using var db = await dbFactory.CreateDbContextAsync(deadline.Token).ConfigureAwait(false);
                if (!db.Database.IsNpgsql()) { return null; }
                DbConnection connection = db.Database.GetDbConnection();
                await connection.OpenAsync(deadline.Token).ConfigureAwait(false);
                foreach (var example in Examples)
                {
                    await using var command = connection.CreateCommand();
                    command.CommandText = example.Sql;
                    command.CommandTimeout = 2;
                    if (await command.ExecuteScalarAsync(deadline.Token).ConfigureAwait(false) is string json)
                    {
                        summaries.Add(Summarize(example.Name, json));
                    }
                }
            }
            catch (Exception ex) when (ex is DbException or TimeoutException or OperationCanceledException
                or InvalidOperationException or JsonException or KeyNotFoundException or FormatException or IndexOutOfRangeException)
            {
                ct.ThrowIfCancellationRequested();
            }

            ct.ThrowIfCancellationRequested();
            _cached = summaries.Count == Examples.Length ? summaries : null;
            _expires = clock.GetUtcNow().AddSeconds(_cached is null ? 30 : 300);
            return _cached;
        }
        finally
        {
            _gate.Release();
        }
    }

    internal static PlanSummary Summarize(string name, string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement[0].GetProperty("Plan");
        double cost = root.GetProperty("Total Cost").GetDouble();
        if (!double.IsFinite(cost) || cost < 0) { throw new JsonException(); }
        int sequential = 0, indexed = 0;
        Count(root);
        return new PlanSummary(name, sequential, indexed, cost);

        void Count(JsonElement node)
        {
            switch (node.GetProperty("Node Type").GetString())
            {
                case "Seq Scan": sequential++; break;
                case "Index Scan" or "Index Only Scan" or "Bitmap Index Scan": indexed++; break;
            }
            if (node.TryGetProperty("Plans", out var children))
            {
                foreach (var child in children.EnumerateArray()) { Count(child); }
            }
        }
    }
}
