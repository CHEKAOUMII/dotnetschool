// User-facing translations for stored codes. Documents never print raw source,
// scope or cycle storage values.
using Pencil2.Application.Teachers;
using Pencil2.Domain.Teachers;

namespace Pencil2.App.Teachers.Documents;

public static class TeacherDocumentLabels
{
    public static string Cycle(string? code) => code?.Trim().ToLowerInvariant() switch
    {
        "secondary_collegial" => "الإعدادي",
        "secondary_qualifiant" => "التأهيلي",
        "primary" => "الابتدائي",
        null or "" => "—",
        _ => code!.Trim(),
    };

    public static string Gender(string? gender) => TeacherListPredicates.ClassifyGender(gender) switch
    {
        TeacherGenderKind.Male => "ذكر",
        TeacherGenderKind.Female => "أنثى",
        _ => gender?.Trim() is { Length: > 0 } value ? value : "—",
    };

    public static string Source(string? source) => source?.Trim() switch
    {
        "agent_xml" => "ملف الوزارة",
        "fet" => "FET",
        "manual" => "يدوي",
        "manager_review" => "مراجعة إدارية",
        "grades_import" => "استيراد النقط",
        null or "" => "—",
        _ => source!.Trim(),
    };

    public static string Scope(Teacher teacher)
    {
        ArgumentNullException.ThrowIfNull(teacher);
        MinistryFunctionClassification classification =
            MinistryFunctionClassifier.Classify(teacher.FunctionCode);
        bool institutionWide =
            string.Equals(teacher.ScopeType, MinistryFunctionClassifier.ScopeTypes.InstitutionWide, StringComparison.Ordinal)
            || classification.ScopeType == TeacherScopeType.InstitutionWide;
        return institutionWide ? "مشترك على مستوى المؤسسة" : "مكلّف";
    }
}