using System.Globalization;
using Pencil2.Application.ImportCenter;

namespace Pencil2.Infrastructure.ImportCenter.Readers;

internal static class ReaderProvenance
{
    public static (bool SectionFromSheetName, bool LevelFromSheetName) ApplyPlacementFallbacks(
        IDictionary<string, string?> values,
        SheetMetadata metadata,
        string sheetName,
        ImportKind kind)
    {
        if (kind == ImportKind.StudentStatus)
        {
            FillMissingValue(values, "section", metadata.Section, null);
            FillMissingValue(values, "level", metadata.Level, null);
            return default;
        }

        bool sectionFromSheetName = FillMissingValue(values, "section", metadata.Section, sheetName);
        bool levelFromSection = FillMissingValue(values, "level", metadata.Level, values["section"]);
        return (sectionFromSheetName, sectionFromSheetName && levelFromSection);
    }

    public static void AddMassarStudentValues(
        IDictionary<string, string?> values,
        int sourceRow,
        SheetMetadata metadata,
        (bool SectionFromSheetName, bool LevelFromSheetName) fallbacks)
    {
        values["__source_row"] = sourceRow.ToString(CultureInfo.InvariantCulture);

        if (!string.IsNullOrWhiteSpace(metadata.SchoolYear))
        {
            values["__sheet_year"] = metadata.SchoolYear;
        }

        if (!string.IsNullOrWhiteSpace(metadata.SchoolName))
        {
            values["__sheet_school"] = metadata.SchoolName;
        }

        if (!string.IsNullOrWhiteSpace(metadata.SchoolCode))
        {
            values["__sheet_school_code"] = metadata.SchoolCode.Trim();
        }

        if (fallbacks.SectionFromSheetName)
        {
            values["__section_from_sheet_name"] = "true";
        }

        if (fallbacks.LevelFromSheetName)
        {
            values["__level_from_sheet_name"] = "true";
        }
    }

    private static bool FillMissingValue(
        IDictionary<string, string?> values,
        string key,
        string metadataValue,
        string? fallbackValue)
    {
        if (values.TryGetValue(key, out string? explicitValue) && !string.IsNullOrWhiteSpace(explicitValue))
        {
            return false;
        }

        bool useFallback = string.IsNullOrWhiteSpace(metadataValue);
        values[key] = useFallback ? fallbackValue : metadataValue;
        return useFallback;
    }
}
