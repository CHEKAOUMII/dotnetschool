using System.Globalization;

namespace Pencil2.App.Common.Documents;

internal readonly record struct PdfRangeResponse(int StatusCode, long Offset, long Count, string? ContentRange)
{
    internal static PdfRangeResponse Describe(string? header, long length)
    {
        if (header is null)
        {
            return new(200, 0, length, null);
        }

        if (!header.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase) || header.Contains(','))
        {
            return Unsatisfied(length);
        }

        string[] parts = header[6..].Split('-');
        if (parts.Length != 2 || length <= 0)
        {
            return Unsatisfied(length);
        }

        long start;
        long end;
        if (parts[0].Length == 0)
        {
            if (!Parse(parts[1], out long suffix) || suffix <= 0)
            {
                return Unsatisfied(length);
            }
            start = Math.Max(0, length - suffix);
            end = length - 1;
        }
        else
        {
            if (!Parse(parts[0], out start) || start < 0 || start >= length)
            {
                return Unsatisfied(length);
            }
            if (parts[1].Length == 0)
            {
                end = length - 1;
            }
            else if (!Parse(parts[1], out end) || end < start)
            {
                return Unsatisfied(length);
            }
            end = Math.Min(end, length - 1);
        }
        return new(206, start, end - start + 1, $"bytes {start}-{end}/{length}");
    }

    private static bool Parse(string text, out long number) =>
        long.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out number);

    private static PdfRangeResponse Unsatisfied(long length) => new(416, 0, 0, $"bytes */{length}");
}
