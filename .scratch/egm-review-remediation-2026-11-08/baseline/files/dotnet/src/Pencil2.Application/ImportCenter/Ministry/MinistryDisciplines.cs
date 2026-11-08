using Pencil2.Application.ImportCenter;
using Pencil2.Domain.Grading;

namespace Pencil2.Application.ImportCenter.Ministry;

/// <summary>
/// Known four-digit ministry discipline codes. Unknown codes are intentionally
/// left unmapped so importers can preserve the source value and report a warning.
/// </summary>
public static class MinistryDisciplines
{
    private static readonly Dictionary<string, MinistryLabels> LabelsByCode =
        new Dictionary<string, MinistryLabels>(StringComparer.Ordinal)
        {
            ["0000"] = new("NEANT", "لا شئ"),
            ["0010"] = new("LINGUISTIQUE", "LINGUISTIQUE"),
            ["0011"] = FromSubject("ARABIC", "ARABE"),
            ["0012"] = FromSubject("FRENCH", "FRANCAIS"),
            ["0013"] = FromSubject("ENGLISH", "ANGLAIS"),
            ["0014"] = FromSubject("SPANISH", "ESPAGNOL"),
            ["0015"] = FromSubject("GERMAN", "ALLEMAND"),
            ["0016"] = FromSubject("ITALIAN", "ITALIEN"),
            ["0017"] = new("AMAZIGHIA", "AMAZIGHIA"),
            ["0018"] = FromSubject("HISTORY_GEOGRAPHY", "HISTOIRE GEOGRAPHIE"),
            ["0019"] = FromSubject("MATH", "MATHEMATIQUES"),
            ["0020"] = FromSubject("EARTH_SCIENCES", "SCIENCES DE LA VIE ET DE LA TERRE"),
            ["0021"] = new("SCIENCES AGRONOMIQUES", "SCIENCES AGRONOMIQUES"),
            ["0022"] = FromSubject("ECONOMICS_STATS", "SCIENCES ECONOMIQUES ET GESTION"),
            ["0023"] = FromSubject("PHYSICS_CHEMISTRY", "PHYSIQUE CHIMIE"),
            ["0024"] = FromSubject("ISLAMIC_EDUCATION", "EDUCATION ISLAMIQUE"),
            ["0025"] = FromSubject("FIQH", "FIKH AL ISLAMI"),
            ["0026"] = FromSubject("PHYSICAL_EDUCATION", "EDUCATION PHYSIQUE"),
            ["0027"] = new("EDUCATION FAMILIALE", "EDUCATION FAMILIALE"),
            ["0028"] = new("EDUCATION PLASTIQUES", "EDUCATION PLASTIQUES"),
            ["0029"] = new("EDUCATION MUSICALE", "EDUCATION MUSICALE"),
            ["0030"] = FromSubject("COMPUTER_SCIENCE", "INFORMATIQUE"),
            ["0033"] = FromSubject("TECHNOLOGY", "TECHNOLOGIE INDUSTRIELLE"),
            ["0034"] = FromSubject("TECHNOLOGY", "TECHNOLOGIE AGRICOLE"),
            ["0035"] = new("DOCUMENTATION", "DOCUMENTATION"),
            ["0036"] = FromSubject("PHILOSOPHY", "PHILOSOPHIE"),
            ["0037"] = FromSubject("TRANSLATION", "TRADUCTION"),
            ["0038"] = FromSubject("TECHNOLOGY", "SCIENCES ET TECHNOLOGIES ELECTRIQUES"),
            ["0039"] = FromSubject("TECHNOLOGY", "SCIENCES ET TECHNOLOGIES MECANIQUES"),
            ["0111"] = new MinistryLabels("Culture artistique", "الثقافة الفنية"),
            ["0112"] = new("ART ET INDUSTRIE GRAPHIQUE", "ART ET INDUSTRIE GRAPHIQUE"),
            ["0113"] = new("GENIE MACANIQUE", "GENIE MACANIQUE"),
            ["0114"] = FromSubject("ELECTRONICS", "GENIE ELECTRIQUE ET ELECTRONIQUE"),
            ["0115"] = FromSubject("ELECTROTECHNICS", "GENIE ELECTRIQUE ET ELECTROTECHNIQUE"),
            ["0116"] = new(
                "GENIE INDUSTRIEL DES PLASTIQUES ET COMPOSITES",
                "GENIE INDUSTRIEL DES PLASTIQUES ET COMPOSITES"),
            ["0117"] = FromSubject("CIVIL_ENGINEERING", "BATIMENT ET GENIE CIVIL"),
            ["0118"] = new("FONDERIE", "FONDERIE"),
            ["0119"] = new("DEPOT ET ENTRETIEN", "المستودع والصيانة"),
            ["0120"] = new("ENTRETIEN MATERIEL INFORMATIQUE", "صيانة الآلات المعلومياتية"),
            ["0310"] = new("BIOLOGIE", "BIOLOGIE"),
            ["0311"] = new("GEOLOGIE", "GEOLOGIE"),
            ["0312"] = new("TERMINOLOGIE", "TERMINOLOGIE"),
            ["0313"] = new("COORDINATION", "COORDINATION"),
            ["0314"] = new("LEGISLATION", "LEGISLATION"),
            ["0316"] = new("METHODOLOGIE", "METHODOLOGIE"),
            ["0317"] = new("PHYSIOLOGIE", "PHYSIOLOGIE"),
            ["0318"] = new("SCIENCE DE L'EDUCATION", "SCIENCE DE L'EDUCATION"),
            ["0319"] = new("ETYMOLOGIE", "ETYMOLOGIE"),
            ["0320"] = new("AUDIO_VISUEL", "AUDIO_VISUEL"),
            ["0321"] = new("DIDACTIQUE", "DIDACTIQUE"),
            ["0322"] = new("SCIENCE ET TECHNIQUE ADMINISTRATIVE", "SCIENCE ET TECHNIQUE ADMINISTRATIVE"),
            ["0323"] = new("AUDIO-VISUEL", "AUDIO-VISUEL"),
            ["0324"] = FromSubject("ENGINEERING_SCIENCES", "Sciences de l’ingénieur"),
            ["9999"] = new("Autres disciplines", "Autres disciplines"),
        };

    public static IReadOnlyDictionary<string, MinistryLabels> ByCode => LabelsByCode;

    /// <summary>Returns null for unknown codes; it never guesses from a label.</summary>
    public static MinistryLabels? GetLabels(string? code) =>
        LabelsByCode.TryGetValue(NormalizeCode(code), out MinistryLabels? labels) ? labels : null;

    private static MinistryLabels FromSubject(string subjectCode, string frenchLabel) =>
        new(
            frenchLabel,
            SubjectCatalog.GetLabel(subjectCode)
                ?? throw new InvalidOperationException($"Subject catalog entry {subjectCode} is missing."));

    private static string NormalizeCode(string? code)
    {
        string normalized = ImportNormalizer.ToLatinDigits(code).Trim();
        return normalized.Length is > 0 and < 4 && normalized.All(char.IsAsciiDigit)
            ? normalized.PadLeft(4, '0')
            : normalized;
    }
}
