// Pencil2 — M3/M4 stage rules + grades (package rules-grades-core).
// Canonical subject codes mirror STAGE_RULES_SUBJECT_CODE_LABELS in js/cc-rules.js.
using Pencil2.Domain.Lookups;

namespace Pencil2.Domain.Grading;

/// <summary>Canonical subject-code catalog (code → Arabic label) with reverse lookup.</summary>
public static class SubjectCatalog
{
    public static readonly IReadOnlyDictionary<string, string> CodeToLabel =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["ARABIC"] = "اللغة العربية",
            ["FRENCH"] = "اللغة الفرنسية",
            ["ENGLISH"] = "اللغة الإنجليزية",
            ["SPANISH"] = "اللغة الإسبانية",
            ["GERMAN"] = "اللغة الألمانية",
            ["ITALIAN"] = "اللغة الإيطالية",
            ["PORTUGUESE"] = "اللغة البرتغالية",
            ["RUSSIAN"] = "اللغة الروسية",
            ["CHINESE"] = "اللغة الصينية",
            ["FOREIGN_LANGUAGE_1"] = "اللغة الأجنبية الأولى",
            ["FOREIGN_LANGUAGE_2"] = "اللغة الأجنبية الثانية",
            ["HISTORY_GEOGRAPHY"] = "التاريخ والجغرافيا",
            ["SOCIAL_STUDIES"] = "الاجتماعيات",
            ["MATH"] = "الرياضيات",
            ["EARTH_SCIENCES"] = "علوم الحياة والأرض",
            ["PHYSICS_CHEMISTRY"] = "الفيزياء والكيمياء",
            ["ISLAMIC_EDUCATION"] = "التربية الإسلامية",
            ["PHYSICAL_EDUCATION"] = "التربية البدنية",
            ["PHYSICAL_EDUCATION_SPORT"] = "التربية البدنية والرياضية",
            ["CONDUCT"] = "المواظبة والسلوك",
            ["COMPUTER_SCIENCE"] = "المعلوميات",
            ["PHILOSOPHY"] = "الفلسفة",
            ["TRANSLATION"] = "الترجمة",
            ["LAW"] = "القانون",
            ["ACCOUNTING_FINANCE"] = "المحاسبة والرياضيات المالية",
            ["ECONOMICS_STATS"] = "الاقتصاد العام والإحصاء",
            ["ECONOMICS_MANAGEMENT"] = "الاقتصاد والتنظيم الإداري للمقاولات",
            ["MANAGEMENT_COMPUTER_SCIENCE"] = "معلوميات التدبير",
            ["ENGINEERING_SCIENCES"] = "علوم المهندس",
            ["DEEP_ACCOUNTING"] = "المحاسبة المعمقة",
            ["QURAN_HADITH"] = "علوم القرآن والحديث",
            ["FIQH"] = "الفقه وأصوله",
            ["TAWHID_ISLAMIC_THOUGHT"] = "التوحيد والفكر الإسلامي",
            ["APPLIED_ARTS"] = "الفنون التطبيقية",
            ["FINE_ARTS"] = "الفنون الجميلة",
            ["ORIGINAL_EDUCATION"] = "التعليم الأصيل",
            ["TECHNOLOGY"] = "التكنولوجيا",
            ["TECHNICAL_SCIENCES"] = "العلوم التقنية",
            ["ELECTRONICS"] = "الإلكترونيك",
            ["ELECTROTECHNICS"] = "الكهروتقنية",
            ["MECHANICS"] = "الميكانيك",
            ["CIVIL_ENGINEERING"] = "الهندسة المدنية",
            ["TOPOGRAPHY"] = "الطوبوغرافيا",
            ["AGRICULTURE"] = "الفلاحة",
            ["AGROFOOD"] = "الصناعة الغذائية",
            ["TOURISM_HOSPITALITY"] = "السياحة والفندقة",
            ["TEXTILE"] = "النسيج",
            ["CONSTRUCTION"] = "البناء والأشغال العامة",
            ["SEWING"] = "الخياطة",
            ["HAIRDRESSING"] = "الحلاقة والتجميل",
            ["SCIENTIFIC_ACTIVITY"] = "النشاط العلمي",
            ["ART_EDUCATION"] = "التربية الفنية",
            ["AMAZIGH"] = "اللغة الأمازيغية",
        };

    /// <summary>
    /// Subjects that carry a CC coefficient but are not assessed by exams, so no
    /// exam count applies to them. «المواظبة والسلوك» is a component of the CC
    /// total (reference document §1), given as one mark per term; no source gives
    /// it an exam count, and none is guessed. A count can still be added later
    /// through exam-counts.csv if an official memo defines one.
    /// </summary>
    public static readonly IReadOnlySet<string> NonExamSubjects =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "CONDUCT" };

    /// <summary>True when <paramref name="subjectCode"/> has no exam count by nature (see <see cref="NonExamSubjects"/>).</summary>
    public static bool IsNonExamSubject(string? subjectCode) =>
        subjectCode is not null && NonExamSubjects.Contains(subjectCode.Trim());

    private static readonly Lazy<IReadOnlyDictionary<string, string>> LabelToCodeLazy = new(() =>
    {
        var index = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (code, label) in CodeToLabel)
        {
            index[LookupNormalizer.Normalize(label)] = code;
        }
        return (IReadOnlyDictionary<string, string>)index;
    });

    /// <summary>Resolves a subject name to its canonical code; null when unmappable (never guessed).</summary>
    public static string? ResolveCode(string? subjectName)
    {
        if (string.IsNullOrWhiteSpace(subjectName))
        {
            return null;
        }

        if (CodeToLabel.ContainsKey(subjectName.Trim()))
        {
            return subjectName.Trim().ToUpperInvariant();
        }

        return LabelToCodeLazy.Value.TryGetValue(LookupNormalizer.Normalize(subjectName), out string? code)
            ? code
            : null;
    }

    public static string? GetLabel(string? subjectCode) =>
        subjectCode is not null && CodeToLabel.TryGetValue(subjectCode, out string? label) ? label : null;
}
