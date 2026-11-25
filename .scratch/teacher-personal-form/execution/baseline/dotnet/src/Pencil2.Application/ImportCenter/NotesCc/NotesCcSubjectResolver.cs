// Pencil2 — K5 → SubjectCatalog mapping (design §3.1). K5 is the authoritative
// Massar subject code; O11 is only a fallback and a cross-check. The embedded JSON
// keeps new Massar codes data-only (no code change).

using System.Globalization;
using System.Text.Json;
using Pencil2.Domain.Grading;

namespace Pencil2.Application.ImportCenter.NotesCc;

/// <summary>The resolved subject and the evidence used to resolve it.</summary>
public sealed record NotesCcSubjectResolution(
    string? Code,
    string? Label,
    string? FileLabelCode,
    bool LabelMismatch)
{
    public bool IsResolved => Code is not null;
}

public static class NotesCcSubjectResolver
{
    private const string ResourceName =
        "Pencil2.Application.ImportCenter.NotesCc.massar-subject-codes.json";

    private static readonly Lazy<Dictionary<string, string>> K5Codes = new(LoadCodes);

    public static NotesCcSubjectResolution Resolve(
        string? massarSubjectCode,
        string? subjectLabel)
    {
        string? k5Code = ResolveK5(massarSubjectCode);
        string? labelCode = ResolveLabel(subjectLabel);
        string? code = k5Code ?? labelCode;

        // K5 wins; a disagreeing label is only a review warning (design §3.1).
        bool mismatch = k5Code is not null
            && labelCode is not null
            && !string.Equals(k5Code, labelCode, StringComparison.OrdinalIgnoreCase);

        return new NotesCcSubjectResolution(
            code,
            SubjectCatalog.GetLabel(code),
            labelCode,
            mismatch);
    }

    public static NotesCcSubjectResolution Resolve(IReadOnlyDictionary<string, string?> metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        return Resolve(
            MetadataValue(metadata, NotesCcMetadataKeys.SubjectCode),
            MetadataValue(metadata, NotesCcMetadataKeys.SubjectLabel));
    }

    /// <summary>K5 lookup; null when the code is not one of the 16 known codes.</summary>
    public static string? ResolveK5(string? massarSubjectCode)
    {
        string key = NormalizeK5Key(massarSubjectCode);
        return key.Length > 0 && K5Codes.Value.TryGetValue(key, out string? code) ? code : null;
    }

    /// <summary>
    /// O11 fallback. The label's « و » is joined to the preceding word so the three
    /// economics labels match the catalog (design §3.1).
    /// </summary>
    public static string? ResolveLabel(string? subjectLabel)
    {
        string text = ImportNormalizer.Text(subjectLabel);
        if (text.Length == 0)
        {
            return null;
        }

        string joined = text.Replace(" و ", " و", StringComparison.Ordinal);
        return SubjectCatalog.ResolveCode(joined) ?? SubjectCatalog.ResolveCode(text);
    }

    /// <summary>
    /// K5 arrives as <c>#0011#</c> or <c>0011</c>; both resolve to the four-digit
    /// key. A numeric <c>11</c> is padded rather than rejected.
    /// </summary>
    internal static string NormalizeK5Key(string? raw)
    {
        string text = ImportNormalizer.ToLatinDigits(raw).Trim();
        text = text.Trim('#').Trim();
        if (text.Length == 0)
        {
            return string.Empty;
        }

        if (text.All(char.IsAsciiDigit) && text.Length < 4)
        {
            text = text.PadLeft(4, '0');
        }

        return text;
    }

    private static string? MetadataValue(
        IReadOnlyDictionary<string, string?> metadata,
        string key) =>
        metadata.TryGetValue(key, out string? value) ? value : null;

    private static Dictionary<string, string> LoadCodes()
    {
        using Stream stream = typeof(NotesCcSubjectResolver).Assembly
            .GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Embedded resource {ResourceName} is missing.");

        Dictionary<string, string> codes =
            JsonSerializer.Deserialize<Dictionary<string, string>>(stream)
            ?? throw new InvalidOperationException($"Embedded resource {ResourceName} is empty.");

        return new Dictionary<string, string>(codes, StringComparer.Ordinal);
    }
}
