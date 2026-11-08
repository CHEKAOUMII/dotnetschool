// F7: UTC instant <-> ISO-8601 UTC text converter.
// Canonical format: yyyy-MM-ddTHH:mm:ss.fffZ (fixed width, lexicographically sortable).

using System.Globalization;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Pencil2.Infrastructure.Data;

public sealed class UtcTextValueConverter : ValueConverter<DateTime, string>
{
    public const string Format = "yyyy-MM-ddTHH:mm:ss.fffZ";

    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;

    public UtcTextValueConverter()
        : base(
            convertToProviderExpression: v => (v.Kind == DateTimeKind.Utc ? v : v.ToUniversalTime()).ToString(Format, Culture),
            convertFromProviderExpression: v => DateTime.ParseExact(
                v,
                Format,
                Culture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal))
    {
    }

    public static string ToText(DateTime value) =>
        (value.Kind == DateTimeKind.Utc ? value : value.ToUniversalTime()).ToString(Format, Culture);

    public static DateTime FromText(string value) =>
        DateTime.ParseExact(value, Format, Culture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
}

public sealed class NullableUtcTextValueConverter : ValueConverter<DateTime?, string?>
{
    public NullableUtcTextValueConverter()
        : base(
            convertToProviderExpression: v => v.HasValue ? UtcTextValueConverter.ToText(v.Value) : null,
            convertFromProviderExpression: v => v == null ? null : UtcTextValueConverter.FromText(v))
    {
    }
}
