// Pencil2 — legacy subject-name aliases (design §6.2).
// Ported from legacy/ma-education-labels.js SUBJECT_LABELS: the French names and
// abbreviations that earlier Electron imports stored in grades.subject instead of
// a canonical label or code. Resolution is exact after normalization; it never
// guesses from a partial match, because the backfill must stay fail-closed.

using System.Globalization;
using System.Text;
using Pencil2.Domain.Grading;

namespace Pencil2.Application.Grading;

public static class MassarSubjectAliases
{
    /// <summary>
    /// Resolves a stored legacy subject name to a canonical <see cref="SubjectCatalog"/>
    /// code: first as a code/label, then through the French alias table. Null when unknown.
    /// </summary>
    public static string? ResolveCode(string? rawSubject)
    {
        if (string.IsNullOrWhiteSpace(rawSubject))
        {
            return null;
        }

        string? direct = SubjectCatalog.ResolveCode(rawSubject);
        if (direct is not null)
        {
            return direct;
        }

        string key = NormalizeKey(rawSubject);
        return key.Length > 0 && Aliases.TryGetValue(key, out string? label)
            ? SubjectCatalog.ResolveCode(label)
            : null;
    }

    /// <summary>Upper-case, accent-free, separator-normalized alias key.</summary>
    internal static string NormalizeKey(string value)
    {
        string decomposed = value.Trim().ToUpperInvariant().Normalize(NormalizationForm.FormD);
        StringBuilder kept = new(decomposed.Length);
        foreach (char ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            kept.Append(ch switch
            {
                '\u2018' or '\u2019' or '\u02bc' => '\'',
                '_' or '-' or '.' => ' ',
                _ => ch,
            });
        }

        return string.Join(' ', kept.ToString().Split(
            (char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static Dictionary<string, string> BuildAliases()
    {
        var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string alias, string label) in RawAliases)
        {
            // Two spellings of the same alias must not disagree; the first wins.
            aliases.TryAdd(NormalizeKey(alias), label);
        }

        return aliases;
    }

    // Ported verbatim from legacy/ma-education-labels.js SUBJECT_LABELS.
    private static readonly (string Alias, string Label)[] RawAliases =
    [
        ("MATHEMATIQUES", "الرياضيات"),
        ("MATH", "الرياضيات"),
        ("MATHS", "الرياضيات"),
        ("SCIENCES MATHEMATIQUES", "الرياضيات"),
        ("SC MATH", "الرياضيات"),
        ("SC MATHS", "الرياضيات"),

        ("PHYSIQUE CHIMIE", "الفيزياء والكيمياء"),
        ("PHYSIQUE-CHIMIE", "الفيزياء والكيمياء"),
        ("PHYSIQUE ET CHIMIE", "الفيزياء والكيمياء"),
        ("PHYSIQUE", "الفيزياء والكيمياء"),
        ("CHIMIE", "الفيزياء والكيمياء"),
        ("SC PHYSIQUE", "الفيزياء والكيمياء"),
        ("SC PHYS", "الفيزياء والكيمياء"),

        ("SCIENCES DE LA VIE ET DE LA TERRE", "علوم الحياة والأرض"),
        ("SC DE LA VIE ET DE LA TERRE", "علوم الحياة والأرض"),
        ("SVT", "علوم الحياة والأرض"),
        ("SCIENCES NATURELLES", "علوم الحياة والأرض"),
        ("SC NAT", "علوم الحياة والأرض"),
        ("SC VIE TERRE", "علوم الحياة والأرض"),

        ("PHILOSOPHIE", "الفلسفة"),
        ("PHILO", "الفلسفة"),

        ("LANGUE ARABE", "اللغة العربية"),
        ("ARABE", "اللغة العربية"),
        ("L ARABE", "اللغة العربية"),

        ("LANGUE FRANCAISE", "اللغة الفرنسية"),
        ("FRANCAIS", "اللغة الفرنسية"),
        ("FRANCAISE", "اللغة الفرنسية"),
        ("LANGUE FRANÇAISE", "اللغة الفرنسية"),
        ("FRANÇAIS", "اللغة الفرنسية"),
        ("L FRANCAISE", "اللغة الفرنسية"),

        ("LANGUE ANGLAISE", "اللغة الإنجليزية"),
        ("ANGLAIS", "اللغة الإنجليزية"),
        ("ANGLAISE", "اللغة الإنجليزية"),
        ("LANGUE ANGLAIS", "اللغة الإنجليزية"),
        ("ENGLISH", "اللغة الإنجليزية"),
        ("L ANGLAISE", "اللغة الإنجليزية"),

        ("ESPAGNOL", "اللغة الإسبانية"),
        ("LANGUE ESPAGNOLE", "اللغة الإسبانية"),
        ("L ESPAGNOLE", "اللغة الإسبانية"),

        ("ALLEMAND", "اللغة الألمانية"),
        ("ITALIEN", "اللغة الإيطالية"),
        ("PORTUGAIS", "اللغة البرتغالية"),
        ("RUSSE", "اللغة الروسية"),
        ("CHINOIS", "اللغة الصينية"),

        ("EDUCATION ISLAMIQUE", "التربية الإسلامية"),
        ("INSTRUCTION ISLAMIQUE", "التربية الإسلامية"),
        ("ISLAMIQUE", "التربية الإسلامية"),
        ("ED ISLAMIQUE", "التربية الإسلامية"),
        ("INSTR ISLAMIQUE", "التربية الإسلامية"),

        ("EDUCATION PHYSIQUE ET SPORTIVE", "التربية البدنية والرياضية"),
        ("ED PHYSIQUE ET SPORTIVE", "التربية البدنية والرياضية"),
        ("EDUCATION PHYSIQUE", "التربية البدنية"),
        ("ED PHYSIQUE", "التربية البدنية"),
        ("EPS", "التربية البدنية"),
        ("SPORT", "التربية البدنية"),

        ("HISTOIRE ET GEOGRAPHIE", "التاريخ والجغرافيا"),
        ("HISTOIRE-GEOGRAPHIE", "التاريخ والجغرافيا"),
        ("HISTOIRE GEOGRAPHIE", "التاريخ والجغرافيا"),
        ("HISTOIRE", "التاريخ والجغرافيا"),
        ("GEOGRAPHIE", "التاريخ والجغرافيا"),
        ("HIST GEO", "التاريخ والجغرافيا"),
        ("HIST ET GEO", "التاريخ والجغرافيا"),
        ("HIST GEOGRAPHIE", "التاريخ والجغرافيا"),

        ("INFORMATIQUE", "المعلوميات"),

        ("ECONOMIE GENERALE", "الاقتصاد العام والإحصاء"),
        ("ECONOMIE GENERALE ET STATISTIQUES", "الاقتصاد العام والإحصاء"),
        ("ECO GENERALE ET STATISTIQUES", "الاقتصاد العام والإحصاء"),
        ("ECO. GENERALE ET STATISTIQUES", "الاقتصاد العام والإحصاء"),
        ("SCIENCES ECONOMIQUES", "الاقتصاد العام والإحصاء"),
        ("ECONOMIE", "الاقتصاد العام والإحصاء"),
        ("ECONOMIE ET ORGANISATION ADMINISTRATIVE DES ENTREPRISES", "الاقتصاد والتنظيم الإداري للمقاولات"),
        ("ECONOMIE ET ORGANISATION DES ENTREPRISES", "الاقتصاد والتنظيم الإداري للمقاولات"),
        ("ECONOMIE ET ORGANISATION", "الاقتصاد والتنظيم الإداري للمقاولات"),
        ("ECO ET ORG ADMIN ENTREPRISE", "الاقتصاد والتنظيم الإداري للمقاولات"),
        ("ECO. ET ORG. ADMIN. ENTREPRISE", "الاقتصاد والتنظيم الإداري للمقاولات"),
        ("ECO ET ORGANISATION", "الاقتصاد والتنظيم الإداري للمقاولات"),
        ("COMPTABILITE ET MATHEMATIQUES FINANCIERES", "المحاسبة والرياضيات المالية"),
        ("COMPTA ET MATHS FINANCIERES", "المحاسبة والرياضيات المالية"),
        ("COMPTABILITE", "المحاسبة والرياضيات المالية"),
        ("INFORMATIQUE DE GESTION", "معلوميات التدبير"),
        ("DROIT", "القانون"),
        ("TRADUCTION", "الترجمة"),

        ("SCIENCES DE L'INGENIEUR", "علوم المهندس"),
        ("SCIENCES DE L INGENIEUR", "علوم المهندس"),
        ("SCIENCES INGENIEURS", "علوم المهندس"),
        ("SC DE L INGENIEUR", "علوم المهندس"),
        ("SI", "علوم المهندس"),

        ("ARTS APPLIQUES", "الفنون التطبيقية"),
        ("DESSIN", "الفنون التطبيقية"),
        ("BEAUX ARTS", "الفنون الجميلة"),

        ("ENSEIGNEMENT ORIGINEL", "التعليم الأصيل"),

        ("TECHNOLOGIE", "التكنولوجيا"),
        ("SCIENCES TECHNIQUES", "العلوم التقنية"),
        ("ELECTRONIQUE", "الإلكترونيك"),
        ("ELECTROTECHNIQUE", "الكهروتقنية"),
        ("MECANIQUE", "الميكانيك"),
        ("GENIE CIVIL", "الهندسة المدنية"),
        ("TOPOGRAPHIE", "الطوبوغرافيا"),
        ("AGRICULTURE", "الفلاحة"),
        ("AGROALIMENTAIRE", "الصناعة الغذائية"),
        ("TOURISME ET HOTELLERIE", "السياحة والفندقة"),
        ("TEXTILE", "النسيج"),
        ("BATIMENT", "البناء والأشغال العامة"),
        ("COUTURE", "الخياطة"),
        ("COIFFURE", "الحلاقة والتجميل"),
    ];

    private static readonly Dictionary<string, string> Aliases = BuildAliases();
}
