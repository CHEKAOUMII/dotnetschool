using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.NotesCc;
using Pencil2.Domain.Grading;

namespace Pencil2.Application.Tests.ImportCenter;

/// <summary>
/// Synthetic NotesCC metadata for preflight tests. Never derived from a real export.
/// </summary>
internal static class NotesCcPreflightFixtures
{
    public const string SchoolCode = "S001";
    public const string SchoolName = "ثانوية الاختبار";

    public static ImportContext Context(
        string schoolYear = "2025/2026",
        string cycleCode = CycleCodes.Collegial,
        string institutionCode = SchoolCode,
        string institutionName = SchoolName) =>
        new(schoolYear, institutionCode, cycleCode, 1, InstitutionName: institutionName);

    public static Dictionary<string, string?> Extra(
        Action<Dictionary<string, string?>>? customize = null)
    {
        var extra = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            [NotesCcMetadataKeys.SchoolCode] = SchoolCode,
            [NotesCcMetadataKeys.ClassId] = "CLS-1",
            [NotesCcMetadataKeys.TeachingType] = "1",
            [NotesCcMetadataKeys.SubjectCode] = "#0019#",
            [NotesCcMetadataKeys.YearId] = "18",
            [NotesCcMetadataKeys.LevelCode] = "2A",
            [NotesCcMetadataKeys.SchoolName] = SchoolName,
            [NotesCcMetadataKeys.LevelLabel] = "الأولى إعدادي",
            [NotesCcMetadataKeys.Section] = "1/1",
            [NotesCcMetadataKeys.Teacher] = "أستاذ",
            [NotesCcMetadataKeys.Session] = "الدورة الأولى",
            [NotesCcMetadataKeys.SubjectLabel] = "الرياضيات",
            [NotesCcMetadataKeys.YearLabel] = "2025/2026",
            [NotesCcMetadataKeys.Markers] = "G:#1#;I:#2#;J:#100#",
            [NotesCcMetadataKeys.AssessmentHeaders] =
                "G:الفرض الأول;I:الفرض الثاني;J:ملاحظات الأستاذ",
        };

        customize?.Invoke(extra);
        return extra;
    }

    public static SheetMetadata Metadata(
        Action<Dictionary<string, string?>>? customize = null)
    {
        Dictionary<string, string?> extra = Extra(customize);
        return new SheetMetadata(
            SchoolName: extra[NotesCcMetadataKeys.SchoolName] ?? string.Empty,
            Level: extra[NotesCcMetadataKeys.LevelLabel] ?? string.Empty,
            Section: extra[NotesCcMetadataKeys.Section] ?? string.Empty,
            SchoolYear: extra[NotesCcMetadataKeys.YearLabel] ?? string.Empty)
        {
            Extra = extra,
        };
    }

    public static PreflightResult Evaluate(
        SheetMetadata metadata,
        ImportContext? context = null) =>
        ImportPreflight.Evaluate(
            ImportKind.Grades,
            "notescc.xlsx",
            context ?? Context(),
            fileMetadata: metadata);
}
