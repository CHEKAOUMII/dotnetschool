// Pencil2 — the header identity of a Massar absence workbook (audit F09).
// The probe returns this before a full row parse so a batch can be grouped by
// (data school year, education cycle) and duplicates scoped by institution
// without reading every student row. Level, section and the L1 nefstat are
// carried as raw evidence for the cycle suggestion; an absent school code
// (normal for L2/L3 exports) stays empty and is never treated as a mismatch.
namespace Pencil2.Application.ImportCenter.Absences;

/// <param name="Layout">Massar layout: L1, L2 or L3 (L4 summaries are refused).</param>
/// <param name="SchoolCode">Institution code (L1 only; empty for L2/L3).</param>
/// <param name="SchoolName">Institution name from the header.</param>
/// <param name="SchoolYear">Data school year label from the header (may be unnormalized).</param>
/// <param name="Level">Education level label (cycle evidence).</param>
/// <param name="Section">Section label (cycle/duplicate evidence).</param>
/// <param name="Month">Single month for L1/L2; empty for the L3 yearly summary.</param>
/// <param name="ClassGuid">Class GUID (L1 cell or file name).</param>
/// <param name="Nefstat">L1 nefstat code (weak cycle evidence).</param>
/// <param name="Session">L1 session label.</param>
public sealed record MassarAbsenceIdentity(
    string Layout,
    string SchoolCode,
    string SchoolName,
    string SchoolYear,
    string Level,
    string Section,
    string Month,
    string ClassGuid,
    string Nefstat,
    string Session)
{
    // Metadata keys shared with the Infrastructure reader layout
    // (MassarAbsenceLayout.MetadataKeys); kept as literals here because the
    // Application layer must not reference Infrastructure. The probe tests
    // pin both sides to the same values.
    private const string LayoutKey = "absence.layout";
    private const string MonthKey = "absence.month";
    private const string ClassGuidKey = "absence.classGuid";
    private const string NefstatKey = "absence.nefstat";
    private const string SessionKey = "absence.session";
    private const string SchoolCodeKey = "school_code";
    private const string SchoolNameKey = "school_name";
    private const string SchoolYearKey = "schoolYear";
    private const string LevelKey = "level";
    private const string SectionKey = "section";

    /// <summary>Builds the identity from a reader/probe header metadata dictionary.</summary>
    public static MassarAbsenceIdentity FromMetadata(IReadOnlyDictionary<string, string?> metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);

        return new MassarAbsenceIdentity(
            Value(metadata, LayoutKey),
            Value(metadata, SchoolCodeKey),
            Value(metadata, SchoolNameKey),
            Value(metadata, SchoolYearKey),
            Value(metadata, LevelKey),
            Value(metadata, SectionKey),
            Value(metadata, MonthKey),
            Value(metadata, ClassGuidKey),
            Value(metadata, NefstatKey),
            Value(metadata, SessionKey));
    }

    private static string Value(IReadOnlyDictionary<string, string?> metadata, string key) =>
        metadata.TryGetValue(key, out string? value) ? value ?? string.Empty : string.Empty;
}
