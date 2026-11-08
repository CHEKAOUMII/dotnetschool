// Pencil2 — NotesCC assessment blocks (design §3.2).
// The row-15 marker is the assessment type; the column position is never trusted.
// The legacy suffix is dual-written into grades.subject so the current averaging,
// student card and teacher-performance readers keep working (R9.4).

using Pencil2.Application.ImportCenter;

namespace Pencil2.Application.ImportCenter.NotesCc;

public static class NotesCcAssessmentKinds
{
    public const string Exam = "exam";
    public const string Activity = "activity";
    public const string Ignored = "ignored";
}

/// <summary>One row-15 assessment marker and its canonical code.</summary>
public sealed record NotesCcAssessment(
    string Marker,
    string Code,
    string HeaderAr,
    string Kind,
    string? LegacySuffix)
{
    public bool IsIgnored => string.Equals(Kind, NotesCcAssessmentKinds.Ignored, StringComparison.Ordinal);

    public bool IsActivity => string.Equals(Kind, NotesCcAssessmentKinds.Activity, StringComparison.Ordinal);
}

public static class NotesCcAssessments
{
    public const string IgnoredMarker = "#100#";

    public static readonly IReadOnlyList<NotesCcAssessment> All =
    [
        new("#1#", "EXAM_1", "الفرض الأول", NotesCcAssessmentKinds.Exam, " (فرض 1)"),
        new("#2#", "EXAM_2", "الفرض الثاني", NotesCcAssessmentKinds.Exam, " (فرض 2)"),
        new("#3#", "EXAM_3", "الفرض الثالث", NotesCcAssessmentKinds.Exam, " (فرض 3)"),
        new("#5#", "EXAM_4", "الفرض الرابع", NotesCcAssessmentKinds.Exam, " (فرض 4)"),
        new("#6#", "ORAL", "الفرض الشفهي", NotesCcAssessmentKinds.Exam, " (الفرض الشفهي)"),
        new("#4#", "ACTIVITIES", "الأنشطة المندمجة", NotesCcAssessmentKinds.Activity, " (الأنشطة المندمجة)"),
        new(IgnoredMarker, string.Empty, "ملاحظات الأستاذ", NotesCcAssessmentKinds.Ignored, null),
    ];

    private static readonly Dictionary<string, NotesCcAssessment> ByMarker =
        All.GroupBy(item => item.Marker, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

    private static readonly Dictionary<string, NotesCcAssessment> ByCode =
        All.Where(item => item.Code.Length > 0)
            .GroupBy(item => item.Code, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

    /// <summary>Resolves a row-15 marker (trimmed, case-sensitive). Null when unknown.</summary>
    public static NotesCcAssessment? ResolveMarker(string? marker)
    {
        string key = (marker ?? string.Empty).Trim();
        return key.Length > 0 && ByMarker.TryGetValue(key, out NotesCcAssessment? assessment)
            ? assessment
            : null;
    }

    /// <summary>Resolves a canonical assessment code. Null when unknown.</summary>
    public static NotesCcAssessment? ResolveCode(string? code)
    {
        string key = (code ?? string.Empty).Trim();
        return key.Length > 0 && ByCode.TryGetValue(key, out NotesCcAssessment? assessment)
            ? assessment
            : null;
    }

    /// <summary>
    /// Cross-checks the row-16 header against the marker's expected Arabic label.
    /// The marker wins, so a disagreement is only a warning (design §3.2). The
    /// ignored notes block never warns.
    /// </summary>
    public static bool HeaderMatches(string? marker, string? header)
    {
        NotesCcAssessment? assessment = ResolveMarker(marker);
        if (assessment is null)
        {
            return false;
        }

        if (assessment.IsIgnored)
        {
            return true;
        }

        string expected = ImportNormalizer.NormalizeKey(assessment.HeaderAr);
        string actual = ImportNormalizer.NormalizeKey(header);
        return actual.Length > 0 && string.Equals(actual, expected, StringComparison.Ordinal);
    }
}
