using System.Globalization;

namespace Pencil2.Infrastructure.Importer;

/// <summary>
/// Timestamp normalization to ISO-8601 UTC text (<c>yyyy-MM-ddTHH:mm:ss.fffZ</c>)
/// per §7. SQLite <c>CURRENT_TIMESTAMP</c>/<c>datetime('now')</c> values are UTC;
/// epoch-ms integers are converted; anything unparseable is rejected, never guessed.
/// </summary>
public static class TimestampNormalizer
{
    public const string Format = "yyyy-MM-ddTHH:mm:ss.fffZ";

    private static readonly string[] SqliteFormats =
    {
        "yyyy-MM-dd HH:mm:ss",
        "yyyy-MM-dd HH:mm:ss.f",
        "yyyy-MM-dd HH:mm:ss.ff",
        "yyyy-MM-dd HH:mm:ss.fff",
        "yyyy-MM-dd'T'HH:mm:ss",
        "yyyy-MM-dd'T'HH:mm:ss.f",
        "yyyy-MM-dd'T'HH:mm:ss.ff",
        "yyyy-MM-dd'T'HH:mm:ss.fff",
        "yyyy-MM-dd",
    };

    /// <summary>
    /// Normalizes one raw source value. Returns null when the value must go to
    /// rejects (with <paramref name="rejectReason"/> set).
    /// </summary>
    public static string? Normalize(object? raw, out string? rejectReason)
    {
        rejectReason = null;
        if (raw is null || raw is DBNull)
        {
            return null;
        }

        if (raw is long l)
        {
            return FromEpochMs(l, out rejectReason);
        }

        if (raw is int i)
        {
            return FromEpochMs(i, out rejectReason);
        }

        if (raw is double d && !double.IsNaN(d) && !double.IsInfinity(d))
        {
            return FromEpochMs((long)d, out rejectReason);
        }

        string? text = Convert.ToString(raw, CultureInfo.InvariantCulture)?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        // Already ISO-8601 with offset designator: parse and re-emit canonical UTC.
        if (text.EndsWith('Z') || text.Contains('+', StringComparison.Ordinal))
        {
            if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dto))
            {
                return dto.UtcDateTime.ToString(Format, CultureInfo.InvariantCulture);
            }

            rejectReason = $"Unparseable ISO timestamp: '{text}'";
            return null;
        }

        // Bare SQLite CURRENT_TIMESTAMP text is UTC by definition.
        if (DateTime.TryParseExact(text, SqliteFormats, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var utc))
        {
            return utc.ToString(Format, CultureInfo.InvariantCulture);
        }

        // Last chance: plain epoch-ms stored as text.
        if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long epochMs))
        {
            return FromEpochMs(epochMs, out rejectReason);
        }

        rejectReason = $"Unparseable timestamp: '{text}'";
        return null;
    }

    private static string? FromEpochMs(long epochMs, out string? rejectReason)
    {
        rejectReason = null;
        // Sanity window: 2000-01-01 .. 2100-01-01. Outside it the column is
        // probably seconds, days, or garbage — reject instead of guessing.
        const long min = 946684800000L;
        const long max = 4102444800000L;
        if (epochMs < min || epochMs > max)
        {
            rejectReason = $"Epoch-ms out of range: {epochMs}";
            return null;
        }
        return DateTimeOffset.FromUnixTimeMilliseconds(epochMs).UtcDateTime
            .ToString(Format, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Backfills <c>CreatedAt</c>/<c>UpdatedAt</c> for imported rows:
    /// <c>UpdatedAt = CreatedAt</c> when absent.
    /// </summary>
    public static (string CreatedAt, string UpdatedAt) BackfillAudits(
        string? createdAt, string? updatedAt, string importTimeUtc)
    {
        string created = createdAt ?? importTimeUtc;
        return (created, updatedAt ?? created);
    }
}
