namespace Pencil2.App.Common.Documents;

internal static class DocumentFileName
{
    internal static string SanitizeSegment(string? value, string fallback = "document")
    {
        string trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return fallback;
        }

        char[] invalid = Path.GetInvalidFileNameChars();
        return new string(trimmed
            .Select(ch => invalid.Contains(ch) || ch is '/' or '\\' ? '_' : ch)
            .ToArray());
    }
}
