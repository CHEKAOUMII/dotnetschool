using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Pencil2.Application.ImportCenter.Ministry;

/// <summary>Bilingual ministry discipline labels, kept separate from subject codes.</summary>
public sealed record MinistryLabels(string French, string Arabic);

/// <summary>
/// French → Arabic fallbacks for ministry lookups whose <c>LA_*</c> column is
/// empty. Ported from the legacy <c>ma-education-labels.js</c> maps
/// (<c>translateGrade</c>, <c>translateCadre</c>, <c>translateMaritalStatus</c>).
/// </summary>
public static partial class MinistryLabelTranslator
{
    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace { get; }

    private static readonly IReadOnlyDictionary<string, string> GradeLabels = Build(
    [
        ("PROF. DE L ENS. SECOND. QUALIFIE 1ER GR.", "أستاذ التعليم الثانوي المؤهَّل – الدرجة الأولى"),
        ("PROF. DE L ENS. SECOND. QUALIFIE 2EME GR.", "أستاذ التعليم الثانوي المؤهَّل – الدرجة الثانية"),
        ("PROF. DE L ENS. SECOND. QUALIFIE 3EME GR.", "أستاذ التعليم الثانوي المؤهَّل – الدرجة الثالثة"),
        ("PROF. DE L ENS. SECOND. QUALIFIE 1ER GR", "أستاذ التعليم الثانوي المؤهَّل – الدرجة الأولى"),
        ("PROF. DE L ENS. SECOND. QUALIFIE 2EME GR", "أستاذ التعليم الثانوي المؤهَّل – الدرجة الثانية"),
        ("PROF. DE L ENS. SECOND. QUALIFIE 3EME GR", "أستاذ التعليم الثانوي المؤهَّل – الدرجة الثالثة"),
        ("PROF. DE L ENS. SECOND. QUALIFIE 1ER GRADE", "أستاذ التعليم الثانوي المؤهَّل – الدرجة الأولى"),
        ("PROF. DE L ENS. SECOND. QUALIFIE 2EME GRADE", "أستاذ التعليم الثانوي المؤهَّل – الدرجة الثانية"),
        ("PROF. DE L ENS. SECOND. QUALIFIE 3EME GRADE", "أستاذ التعليم الثانوي المؤهَّل – الدرجة الثالثة"),
        ("PROF DE L ENS SECOND QUALIFIE 1ER GR", "أستاذ التعليم الثانوي المؤهَّل – الدرجة الأولى"),
        ("PROF DE L ENS SECOND QUALIFIE 2EME GR", "أستاذ التعليم الثانوي المؤهَّل – الدرجة الثانية"),
        ("PROF DE L ENS SECOND QUALIFIE 3EME GR", "أستاذ التعليم الثانوي المؤهَّل – الدرجة الثالثة"),
        ("SPECIALISTE PEDAGOGIQUE DE 1EME GR", "متخصص تربوي – الدرجة الأولى"),
        ("SPECIALISTE PEDAGOGIQUE DE 1ER GR", "متخصص تربوي – الدرجة الأولى"),
        ("SPECIALISTE PEDAGOGIQUE DE 2EME GR", "متخصص تربوي – الدرجة الثانية"),
        ("SPECIALISTE PEDAGOGIQUE DE 3EME GR", "متخصص تربوي – الدرجة الثالثة"),
        ("SPECIALISTE PEDAGOGIQUE DE 1EME GRADE", "متخصص تربوي – الدرجة الأولى"),
        ("SPECIALISTE PEDAGOGIQUE DE 2EME GRADE", "متخصص تربوي – الدرجة الثانية"),
        ("SPECIALISTE PEDAGOGIQUE DE 3EME GRADE", "متخصص تربوي – الدرجة الثالثة"),
        ("ADMINISTRATEUR PEDAGOGIQUE", "إداري تربوي"),
        ("ADMINISTRATEUR PEDAGOGIQUE GRADE PRINCIPAL", "إداري تربوي – درجة رئيسية"),
        ("ADMINISTRATEUR PEDAGOGIQUE - GRADE PRINCIPAL", "إداري تربوي – درجة رئيسية"),
        ("ADMINISTRATEUR PEDAGOGIQUE ECHELLE 11", "إداري تربوي – السلم 11"),
        ("CADRE ADJOINT PEDAGOGIQUE", "إطار مساعد تربوي"),
        ("PROF. DE L ENS. PRIMAIRE 1ER GR.", "أستاذ التعليم الابتدائي – الدرجة الأولى"),
        ("PROF. DE L ENS. PRIMAIRE 2EME GR.", "أستاذ التعليم الابتدائي – الدرجة الثانية"),
        ("PROF. DE L ENS. PRIMAIRE 3EME GR.", "أستاذ التعليم الابتدائي – الدرجة الثالثة"),
        ("PROF. DE L ENS. COL. QUALIFIE 1ER GR.", "أستاذ التعليم الإعدادي المؤهَّل – الدرجة الأولى"),
        ("PROF. DE L ENS. COL. QUALIFIE 2EME GR.", "أستاذ التعليم الإعدادي المؤهَّل – الدرجة الثانية"),
        ("PROF. DE L ENS. COL. QUALIFIE 3EME GR.", "أستاذ التعليم الإعدادي المؤهَّل – الدرجة الثالثة"),
        ("INSPECTEUR DE L ENSEIGNEMENT SECONDAIRE", "مفتش التعليم الثانوي"),
        ("DIRECTEUR D ETABLISSEMENT", "مدير مؤسسة"),
        ("CONSEILLER PEDAGOGIQUE", "مستشار تربوي"),
    ]);

    private static readonly IReadOnlyDictionary<string, string> CadreLabels = Build(
    [
        ("PROFESSEUR DE L ENS SECONDAIRE QUALIFIE", "أستاذ التعليم الثانوي المؤهَّل"),
        ("PROFESSEUR DE L ENSEIGNEMENT SECONDAIRE QUALIFIE", "أستاذ التعليم الثانوي المؤهَّل"),
        ("PROF DE L ENS SECONDAIRE QUALIFIE", "أستاذ التعليم الثانوي المؤهَّل"),
        ("PROFESSEUR DE L ENSEIG SECONDAIRE QUALIF", "أستاذ التعليم الثانوي المؤهَّل"),
        ("PROFESSEUR DE L ENSEIG. SECONDAIRE QUALIF", "أستاذ التعليم الثانوي المؤهَّل"),
        ("PROFESSEUR DE L ENSEIG. SECONDAIRE QUALIF.", "أستاذ التعليم الثانوي المؤهَّل"),
        ("CADRE SPECIALISTE PEDAGOGIQUE", "إطار متخصص تربوي"),
        ("SPECIALISTE PEDAGOGIQUE", "متخصص تربوي"),
        ("ADMINISTRATEUR PEDAGOGIQUE", "إداري تربوي"),
        ("INSPECTEUR DE L ENSEIGNEMENT SECONDAIRE", "مفتش التعليم الثانوي"),
        ("INSPECTEUR DE L ENS. SECONDAIRE", "مفتش التعليم الثانوي"),
        ("PROFESSEUR DE L ENS PRIMAIRE", "أستاذ التعليم الابتدائي"),
        ("PROFESSEUR DE L ENSEIGNEMENT PRIMAIRE", "أستاذ التعليم الابتدائي"),
        ("PROFESSEUR DE L ENS SECONDAIRE COLLEGIAL", "أستاذ التعليم الإعدادي"),
        ("CONSEILLER D ORIENTATION", "مستشار التوجيه"),
        ("DIRECTEUR D ETABLISSEMENT", "مدير مؤسسة"),
        ("PROF ENS SEC QUAL", "أستاذ التعليم الثانوي المؤهَّل"),
        ("PROF ENS SEC", "أستاذ التعليم الثانوي"),
        ("PROF ENS PRIM", "أستاذ التعليم الابتدائي"),
        ("PROF ENS COLL", "أستاذ التعليم الإعدادي"),
        ("ADM PED", "إداري تربوي"),
        ("CONS ORI", "مستشار التوجيه"),
        ("DIR ETB", "مدير مؤسسة"),
        ("INS ENS", "مفتش التعليم"),
    ]);

    private static readonly IReadOnlyDictionary<string, string> MaritalLabels = Build(
    [
        ("CELIBATAIRE", "أعزب"),
        ("MARIE", "متزوج"),
        ("MARIE(E)", "متزوج"),
        ("DIVORCE", "مطلق"),
        ("VEUF", "أرمل"),
        ("VEUF(VE)", "أرمل"),
        ("1", "أعزب"),
        ("2", "متزوج"),
        ("3", "مطلق"),
        ("4", "أرمل"),
    ]);

    public static string? TranslateGrade(string? french) => Lookup(GradeLabels, french);

    public static string? TranslateCadre(string? french) => Lookup(CadreLabels, french);

    public static string? TranslateMaritalStatus(string? french) => Lookup(MaritalLabels, french);

    private static string? Lookup(IReadOnlyDictionary<string, string> labels, string? french)
    {
        string key = Normalize(french);
        return key.Length > 0 && labels.TryGetValue(key, out string? arabic) ? arabic : null;
    }

    private static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        // Uppercase, drop accents and the punctuation variants the ministry
        // export mixes ("PROF. DE L'ENS." / "PROF DE L ENS"), collapse spaces.
        string decomposed = value.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (char character in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark
                || character is '.' or '\'' or '\u2019' or '`')
            {
                continue;
            }

            builder.Append(character);
        }

        return Whitespace.Replace(builder.ToString().ToUpperInvariant(), " ").Trim();
    }

    private static Dictionary<string, string> Build(
        IEnumerable<(string French, string Arabic)> labels)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string french, string arabic) in labels)
        {
            map.TryAdd(Normalize(french), arabic);
        }

        return map;
    }
}
