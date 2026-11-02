using System.Globalization;
using System.Text.RegularExpressions;
using Pencil2.Application.StageRules;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;

namespace Pencil2.Application.Profile;

public sealed record GuidanceSubjectMatch(string Subject, double Average);
public sealed record GuidanceResult(bool Applicable, double? AlignmentScore, string? Stream,
    double? LiteraryAverage, double? ScienceAverage, string Tone, string Title, string Body);

public static class GuidanceAnalysis
{
    private static readonly IReadOnlyDictionary<string, string> Branches = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["TCS"] = "tc_sci", ["TCLSH"] = "tc_lit", ["1BACSM"] = "sm_a", ["1BACSE"] = "se",
        ["1BACSEG"] = "eco", ["1BACSH"] = "sh", ["2BACSMA"] = "sm_a", ["2BACSMB"] = "sm_b",
        ["2BACSP"] = "sp", ["2BACSVT"] = "svt", ["2BACSEC"] = "eco", ["2BACSGC"] = "gc",
        ["2BACLET"] = "lettres", ["2BACSH"] = "sh", ["2BACAO"] = "other",
    };
    private static readonly HashSet<string> ScienceStreams = ["tc_sci", "sm_a", "sm_b", "sp", "svt", "se", "eco", "gc", "tech"];
    private static readonly HashSet<string> LiteraryStreams = ["tc_lit", "lettres", "sh"];
    private static readonly IReadOnlyDictionary<string, (string Include, string? Exclude)> Matchers =
        new Dictionary<string, (string, string?)>(StringComparer.Ordinal)
        {
            ["lit_arabic"] = ("عرب|arabe", "مغرب|تاريخ|جغراف"),
            ["lit_french"] = (@"فرنس|francais|francaise|franc|اجنبيه\s*اول|langue\s*etrangere\s*prem|premiere\s*langue", null),
            ["lit_english"] = (@"انجلي|anglais|english|اجنبيه\s*ثان|langue\s*etrangere\s*deux|deuxieme\s*langue", null),
            ["lit_philosophy"] = ("فلسف|philo", null),
            ["lit_history"] = ("تاريخ|جغراف|اجتماعي|histoire|geograph|social", "اقتصاد|اسلام"),
            ["sci_math"] = ("رياض|math", "مالي|phys|فيزي|اقتصاد"),
            ["sci_physics"] = (@"فيزي|كيمياء|physique|chimie|\bphys\b", null),
            ["sci_svt"] = ("حياه|ارض|svt|sciences de la vie|vie et de la terre|طبيع", null),
        };
    private static readonly string[] LiteraryKeys = ["lit_arabic", "lit_french", "lit_english", "lit_philosophy", "lit_history"];
    private static readonly string[] ScienceKeys = ["sci_math", "sci_physics", "sci_svt"];

    public static string? StreamForSection(string? section)
    {
        string? branch = BranchDetection.DetectBranch(section);
        return branch is null ? null : Branches.GetValueOrDefault(branch);
    }

    public static IReadOnlyDictionary<string, GuidanceSubjectMatch> MatchSubjects(IReadOnlyDictionary<string, double> subjectAverages)
    {
        var matches = new Dictionary<string, GuidanceSubjectMatch>(StringComparer.Ordinal);
        foreach ((string key, (string include, string? exclude)) in Matchers)
        {
            foreach ((string subject, double average) in subjectAverages)
            {
                string normalized = LookupNormalizer.Normalize(subject);
                if (!double.IsFinite(average) || !Regex.IsMatch(normalized, include)
                    || (exclude is not null && Regex.IsMatch(normalized, exclude)))
                {
                    continue;
                }
                if (!matches.TryGetValue(key, out GuidanceSubjectMatch? existing) || subject.Length > existing.Subject.Length)
                {
                    matches[key] = new GuidanceSubjectMatch(subject, average);
                }
            }
        }
        return matches;
    }

    public static GuidanceResult Analyze(string? cycle, string? stream, IReadOnlyDictionary<string, double?> values)
    {
        double? literary = Average(values, LiteraryKeys);
        double? science = Average(values, ScienceKeys);
        if (cycle != CycleCodes.Qualifiant)
        {
            return new GuidanceResult(false, null, stream, literary, science, "neutral", "التوجيه حسب الشعب خاص بالسلك التأهيلي",
                "تحليل الانسجام مع الشعب يعتمد شعب السلك الثانوي التأهيلي، ولا ينطبق على السلك الحالي.");
        }
        if (string.IsNullOrWhiteSpace(stream) || literary is null || science is null)
        {
            string body = string.IsNullOrWhiteSpace(stream) && literary is null && science is null
                ? "تُعبَّأ المعدلات والشعبة تلقائياً من النتائج الدراسية والقسم. إن لم تظهر، استخدم «تحديث من النتائج»."
                : "يحتاج التحليل إلى الشعبة الحالية ومعدل واحد على الأقل في كل مجموعة من المواد.";
            return new GuidanceResult(false, null, stream, literary, science, "neutral", "بانتظار الربط مع النتائج", body);
        }
        double diff = science.Value - literary.Value;
        if (ScienceStreams.Contains(stream))
        {
            return ForFamily(stream, literary.Value, science.Value, diff, true);
        }
        if (LiteraryStreams.Contains(stream))
        {
            return ForFamily(stream, literary.Value, science.Value, -diff, false);
        }
        return new GuidanceResult(true, 60, stream, literary, science, "ok", "تحليل عام للنتائج",
            $"معدل الأدبية: {Format(literary.Value)} — معدل العلمية: {Format(science.Value)}. قارن النتائج مع متطلبات الشعبة المختارة.");
    }

    private static GuidanceResult ForFamily(string stream, double literary, double science, double advantage, bool scientific)
    {
        string family = scientific ? "العلمية" : "الأدبية";
        string higher = scientific ? "الأدبية" : "العلمية";
        double own = scientific ? science : literary;
        double other = scientific ? literary : science;
        if (advantage >= 1.5)
        {
            return new GuidanceResult(true, 88, stream, literary, science, "good", $"انسجام جيد مع الشعبة {family}",
                $"معدل المواد {family} ({Format(own)}) أعلى من {higher} ({Format(other)}) — النتائج تدعم الشعبة الحالية.");
        }
        if (advantage >= 0)
        {
            return new GuidanceResult(true, 72, stream, literary, science, "good", $"انسجام مقبول مع الشعبة {family}",
                $"المواد {family} قريبة من {higher}. يُستحسن تعزيز المواد {family} الأساسية.");
        }
        if (advantage >= -2)
        {
            return new GuidanceResult(true, 48, stream, literary, science, "warn", "انسجام ضعيف نسبياً",
                $"معدل المواد {higher} ({Format(other)}) أعلى من {family} ({Format(own)}). راجع مدى ملاءمة الشعبة {family} الحالية.");
        }
        string body = scientific
            ? "النتائج الأدبية أعلى بكثير. يُفضّل دراسة إعادة التوجيه نحو شعبة أدبية أو علوم إنسانية."
            : "النتائج العلمية أعلى بكثير. يُفضّل دراسة إعادة التوجيه نحو شعبة علمية.";
        return new GuidanceResult(true, 28, stream, literary, science, "danger", "عدم انسجام واضح", body);
    }

    private static double? Average(IReadOnlyDictionary<string, double?> values, IEnumerable<string> keys)
    {
        double[] entered = keys.Select(key => values.GetValueOrDefault(key))
            .Where(value => value is >= 0 and <= 20 && double.IsFinite(value.Value)).Select(value => value!.Value).ToArray();
        return entered.Length == 0 ? null : entered.Average();
    }

    private static string Format(double number) => number.ToString("F2", CultureInfo.InvariantCulture);
}
