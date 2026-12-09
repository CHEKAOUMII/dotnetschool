namespace Pencil2.Application.ImportCenter.Ppr;

/// <summary>
/// Shared teacher-name fallback for the PPR validator (preview) and committer.
/// A row is name-valid when either the Arabic or the French name is present,
/// matching the reader, which fills <c>full_name</c> from the Latin parts when
/// the Arabic parts are absent. For an existing teacher, an absent Arabic
/// source name never overwrites the stored authoritative name with the French
/// fallback; the French fallback only fills a missing stored name (this is
/// also how a new teacher receives its display name).
/// </summary>
internal static class PprTeacherNameResolver
{
    public static string? SourceFullName(IReadOnlyDictionary<string, string?> values) =>
        values.TryGetValue("full_name_ar", out string? arabicFullName)
            ? arabicFullName
            : values.GetValueOrDefault("full_name");

    public static string? FallbackFullName(IReadOnlyDictionary<string, string?> values) =>
        NonEmpty(values.GetValueOrDefault("full_name")) ?? values.GetValueOrDefault("full_name_fr");

    public static bool HasAnyName(string? arabicFullName, string? frenchFullName) =>
        NonEmpty(arabicFullName) is not null || NonEmpty(frenchFullName) is not null;

    public static string ResolveFullName(
        string? existingFullName,
        string? arabicFullName,
        string? frenchFullName)
    {
        string? arabic = NonEmpty(arabicFullName);
        if (arabic is not null)
        {
            return arabic;
        }

        if (!string.IsNullOrWhiteSpace(existingFullName))
        {
            return existingFullName;
        }

        return NonEmpty(frenchFullName) ?? existingFullName ?? string.Empty;
    }

    private static string? NonEmpty(string? value)
    {
        string text = ImportNormalizer.Text(value);
        return text.Length == 0 ? null : text;
    }
}
