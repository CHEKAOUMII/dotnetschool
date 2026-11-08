// Pencil2 — the self-describing identity of a NotesCC workbook (design §2.3).
// The probe returns this before the full row parse so a batch can be grouped by
// year/cycle and duplicates detected without reading every student row.

namespace Pencil2.Application.ImportCenter.NotesCc;

public sealed record NotesCcIdentity(
    string SchoolCode,
    string ClassId,
    string TeachingType,
    string SubjectCode,
    string YearId,
    string LevelCode,
    string SchoolName,
    string LevelLabel,
    string Section,
    string TeacherName,
    string Session,
    string SubjectLabel,
    string YearLabel)
{
    /// <summary>Builds the identity from the reader/probe metadata dictionary.</summary>
    public static NotesCcIdentity FromMetadata(IReadOnlyDictionary<string, string?> metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);

        return new NotesCcIdentity(
            Value(metadata, NotesCcMetadataKeys.SchoolCode),
            Value(metadata, NotesCcMetadataKeys.ClassId),
            Value(metadata, NotesCcMetadataKeys.TeachingType),
            Value(metadata, NotesCcMetadataKeys.SubjectCode),
            Value(metadata, NotesCcMetadataKeys.YearId),
            Value(metadata, NotesCcMetadataKeys.LevelCode),
            Value(metadata, NotesCcMetadataKeys.SchoolName),
            Value(metadata, NotesCcMetadataKeys.LevelLabel),
            Value(metadata, NotesCcMetadataKeys.Section),
            Value(metadata, NotesCcMetadataKeys.Teacher),
            Value(metadata, NotesCcMetadataKeys.Session),
            Value(metadata, NotesCcMetadataKeys.SubjectLabel),
            Value(metadata, NotesCcMetadataKeys.YearLabel));
    }

    private static string Value(IReadOnlyDictionary<string, string?> metadata, string key) =>
        metadata.TryGetValue(key, out string? value) ? value ?? string.Empty : string.Empty;
}
