// Exact port of js/bm-scoring.js (M5): Tab_Score computation layer.
// Divisors are derived from the tables plus caps, exactly like the JS module,
// so maxima stay in lock-step with the scoring rules (no magic numbers).

using Pencil2.Domain.Profile;

namespace Pencil2.Application.Profile;

public static class BmScoringEngine
{
    private static readonly Dictionary<string, Dictionary<string, int>> EcoTable = new(StringComparer.Ordinal)
    {
        ["eco_status"] = new(StringComparer.Ordinal) { ["good"] = 0, ["avg"] = 15, ["poor"] = 30, ["vpoor"] = 40 },
        ["income_source"] = new(StringComparer.Ordinal) { ["stable"] = 0, ["unstable"] = 10, ["none"] = 20 },
    };

    private static readonly Dictionary<string, Dictionary<string, int>> SocTable = new(StringComparer.Ordinal)
    {
        ["family_status"] = new(StringComparer.Ordinal) { ["complete"] = 0, ["divorced"] = 15, ["widow"] = 10, ["absent"] = 15 },
        ["parents_edu"] = new(StringComparer.Ordinal) { ["high"] = 0, ["mid"] = 5, ["low"] = 10, ["none"] = 15 },
        ["housing"] = new(StringComparer.Ordinal) { ["good"] = 0, ["crowded"] = 10, ["bad"] = 20 },
        ["study_place"] = new(StringComparer.Ordinal) { ["yes"] = 0, ["partial"] = 5, ["no"] = 10 },
        ["teachers_rel"] = new(StringComparer.Ordinal) { ["good"] = 0, ["neutral"] = 5, ["bad"] = 10 },
        ["peers_rel"] = new(StringComparer.Ordinal) { ["good"] = 0, ["neutral"] = 5, ["bad"] = 10 },
    };

    private static readonly Dictionary<string, Dictionary<string, int>> HealthTable = new(StringComparer.Ordinal)
    {
        ["health_gen"] = new(StringComparer.Ordinal) { ["good"] = 0, ["avg"] = 10, ["bad"] = 20 },
        ["disability"] = new(StringComparer.Ordinal) { ["none"] = 0, ["yes"] = 15 },
        ["sleep"] = new(StringComparer.Ordinal) { ["good"] = 0, ["avg"] = 5, ["bad"] = 10 },
        ["nutrition"] = new(StringComparer.Ordinal) { ["good"] = 0, ["avg"] = 5, ["bad"] = 10 },
        ["psych_referral"] = new(StringComparer.Ordinal) { ["no"] = 0, ["maybe"] = 5, ["yes"] = 10 },
    };

    private static readonly HashSet<string> HealthRedflagSymptoms = new(StringComparer.Ordinal)
    {
        "self_harm", "suicidal_ideation", "psychosis", "dissociation"
    };

    // 1-indexed scale tables; index 0 = "no selection".
    private static readonly int[] MoodPoints = [0, 15, 10, 5, 2, 0];
    private static readonly int[] MotivPoints = [0, 10, 7, 4, 1, 0];
    private static readonly int[] ConfPoints = [0, 10, 7, 4, 1, 0];

    private const int EcoDistanceMax = 5;
    private const int EcoUnmetNeedsCap = 20;
    private const int SocRisksCap = 25;
    private const int HealthDisordersCap = 24;
    private const int HealthSubstancesCap = 20;
    private const int HealthPsychCap = 30;
    private const int FollowupContactsMax = 25;
    private const int FollowupActionsBase = 50;
    private const int FollowupNextDatePts = 10;
    private const int FollowupPhonePts = 10;

    private static readonly int EcoDivisor = SumOfMaxes(EcoTable) + EcoDistanceMax + EcoUnmetNeedsCap;
    private static readonly int SocDivisor = SumOfMaxes(SocTable) + SocRisksCap;
    private static readonly int HealthDivisor = SumOfMaxes(HealthTable)
        + HealthDisordersCap + HealthSubstancesCap + HealthPsychCap
        + MoodPoints.Max() + MotivPoints.Max() + ConfPoints.Max();
    private static readonly int FollowupDivisor =
        FollowupContactsMax + FollowupActionsBase + FollowupNextDatePts + FollowupPhonePts;

    public static BmScore Compute(BmAxis axis, IReadOnlyDictionary<string, object?> data) =>
        axis switch
        {
            BmAxis.Economic => ComputeEconomic(data),
            BmAxis.Social => ComputeSocial(data),
            BmAxis.Health => ComputeHealth(data),
            BmAxis.Followup => ComputeFollowup(data),
            BmAxis.Socioeconomic => ComputeSocioeconomic(
                GetDict(data, "economic"), GetDict(data, "social")),
            BmAxis.Guidance => ComputeGuidance(data),
            _ => throw new ArgumentOutOfRangeException(nameof(axis))
        };

    public static BmScore ComputeEconomic(IReadOnlyDictionary<string, object?> data)
    {
        bool hasAny = false;
        int raw = 0;
        var subs = new Dictionary<string, object?>();

        if (data.TryGetValue("eco_status", out object? eco) && eco is not null)
        {
            hasAny = true;
            int pts = Lookup(EcoTable["eco_status"], eco);
            raw += pts;
            subs["eco_status"] = pts;
        }

        if (data.TryGetValue("income_source", out object? income) && income is not null)
        {
            hasAny = true;
            int pts = Lookup(EcoTable["income_source"], income);
            raw += pts;
            subs["income_source"] = pts;
        }

        double? km = ToDouble(data.GetValueOrDefault("distance_km"));
        if (km.HasValue && double.IsFinite(km.Value) && km.Value > 0)
        {
            hasAny = true;
            int pts = km.Value > 10 ? EcoDistanceMax : 0;
            raw += pts;
            subs["distance_km"] = pts;
        }

        var programs = ToList(data.GetValueOrDefault("support_programs"));
        if (programs.Count > 0)
        {
            hasAny = true;
            int reduction = programs.Count * 5;
            raw = Math.Max(0, raw - reduction);
            subs["support_programs"] = -reduction;
        }

        var needs = ToList(data.GetValueOrDefault("unmet_needs"));
        if (needs.Count > 0)
        {
            hasAny = true;
            int pts = Math.Min(needs.Count * 5, EcoUnmetNeedsCap);
            raw += pts;
            subs["unmet_needs"] = pts;
        }

        if (!hasAny)
        {
            return new BmScore(null, null, new Dictionary<string, object?>());
        }

        double score = Clamp100((double)raw / EcoDivisor * 100);
        return new BmScore(Round2(score), LevelLabel(score), subs);
    }

    public static BmScore ComputeSocial(IReadOnlyDictionary<string, object?> data)
    {
        bool hasAny = false;
        int raw = 0;
        var subs = new Dictionary<string, object?>();

        string[] radioFields = ["family_status", "parents_edu", "housing", "study_place", "teachers_rel", "peers_rel"];
        foreach (string field in radioFields)
        {
            object? val = data.GetValueOrDefault(field);
            if (val is not null && val is not "")
            {
                hasAny = true;
                int pts = SocTable.TryGetValue(field, out var table) ? Lookup(table, val) : 0;
                raw += pts;
                subs[field] = pts;
            }
        }

        var risks = ToList(data.GetValueOrDefault("social_risks"));
        if (risks.Count > 0)
        {
            hasAny = true;
            int pts = Math.Min(risks.Count * 5, SocRisksCap);
            raw += pts;
            subs["social_risks"] = pts;
        }

        if (!hasAny)
        {
            return new BmScore(null, null, new Dictionary<string, object?>());
        }

        double score = Clamp100((double)raw / SocDivisor * 100);
        return new BmScore(Round2(score), LevelLabel(score), subs);
    }

    public static BmScore ComputeHealth(IReadOnlyDictionary<string, object?> data)
    {
        bool hasAny = false;
        int raw = 0;
        var subs = new Dictionary<string, object?>();

        string[] radioFields = ["health_gen", "disability", "sleep", "nutrition", "psych_referral"];
        foreach (string field in radioFields)
        {
            object? val = data.GetValueOrDefault(field);
            if (val is not null && val is not "")
            {
                hasAny = true;
                int pts = HealthTable.TryGetValue(field, out var table) ? Lookup(table, val) : 0;
                raw += pts;
                subs[field] = pts;
            }
        }

        var disorders = ToList(data.GetValueOrDefault("learning_disorders"));
        if (disorders.Count > 0)
        {
            hasAny = true;
            int pts = Math.Min(disorders.Count * 8, HealthDisordersCap);
            raw += pts;
            subs["learning_disorders"] = pts;
        }

        var substances = ToList(data.GetValueOrDefault("substances"));
        if (substances.Count > 0)
        {
            hasAny = true;
            int pts = Math.Min(substances.Count * 10, HealthSubstancesCap);
            raw += pts;
            subs["substances"] = pts;
        }

        var symptoms = ToList(data.GetValueOrDefault("psych_symptoms"));
        if (symptoms.Count > 0)
        {
            hasAny = true;
            int pts = Math.Min(symptoms.Sum(s => HealthRedflagSymptoms.Contains(s) ? 12 : 5), HealthPsychCap);
            raw += pts;
            subs["psych_symptoms"] = pts;
        }

        if (data.GetValueOrDefault("mood") is not null)
        {
            hasAny = true;
            int pts = ScalePoints(MoodPoints, data["mood"]);
            raw += pts;
            subs["mood"] = pts;
        }

        if (data.GetValueOrDefault("motivation") is not null)
        {
            hasAny = true;
            int pts = ScalePoints(MotivPoints, data["motivation"]);
            raw += pts;
            subs["motivation"] = pts;
        }

        if (data.GetValueOrDefault("confidence") is not null)
        {
            hasAny = true;
            int pts = ScalePoints(ConfPoints, data["confidence"]);
            raw += pts;
            subs["confidence"] = pts;
        }

        if (!hasAny)
        {
            return new BmScore(null, null, new Dictionary<string, object?>());
        }

        double score = Clamp100((double)raw / HealthDivisor * 100);
        return new BmScore(Round2(score), LevelLabel(score), subs);
    }

    public static BmScore ComputeFollowup(IReadOnlyDictionary<string, object?> data)
    {
        // JS Number(x) || 0: NaN/empty/null all become 0.
        double calls = Math.Max(0, JsNumberOrZero(data.GetValueOrDefault("calls_count")));
        double meetings = Math.Max(0, JsNumberOrZero(data.GetValueOrDefault("meetings_count")));
        var actions = ToList(data.GetValueOrDefault("actions_taken"));

        bool callsAbsent = IsAbsent(data.GetValueOrDefault("calls_count"));
        bool meetingsAbsent = IsAbsent(data.GetValueOrDefault("meetings_count"));
        bool noNextDate = IsAbsent(data.GetValueOrDefault("next_date"));
        bool noPhone = IsAbsent(data.GetValueOrDefault("guardian_phone"));

        if (callsAbsent && meetingsAbsent && actions.Count == 0 && noNextDate && noPhone)
        {
            return new BmScore(null, null, new Dictionary<string, object?>());
        }

        var subs = new Dictionary<string, object?>();
        double totalContacts = calls + meetings;
        int contactPts = totalContacts == 0 ? FollowupContactsMax : totalContacts <= 2 ? 15 : 5;
        subs["contacts"] = contactPts;

        int actionPts = Math.Max(0, FollowupActionsBase - actions.Count * 5);
        subs["actions_taken"] = actionPts;

        int datePts = noNextDate ? FollowupNextDatePts : 0;
        subs["next_date"] = datePts;

        int phonePts = noPhone ? FollowupPhonePts : 0;
        subs["guardian_phone"] = phonePts;

        int raw = contactPts + actionPts + datePts + phonePts;
        double score = Clamp100((double)raw / FollowupDivisor * 100);
        return new BmScore(Round2(score), LevelLabel(score), subs);
    }

    public static BmScore ComputeSocioeconomic(
        IReadOnlyDictionary<string, object?> ecoData,
        IReadOnlyDictionary<string, object?> socialData)
    {
        var eco = ComputeEconomic(ecoData);
        var soc = ComputeSocial(socialData);
        var parts = new List<double>();
        if (eco.Score.HasValue)
        {
            parts.Add(eco.Score.Value);
        }

        if (soc.Score.HasValue)
        {
            parts.Add(soc.Score.Value);
        }

        var subs = new Dictionary<string, object?>
        {
            ["economic"] = eco.Score,
            ["social"] = soc.Score,
            ["economicDetail"] = eco.SubScores,
            ["socialDetail"] = soc.SubScores
        };
        if (parts.Count == 0)
        {
            return new BmScore(null, null, subs);
        }

        double score = Clamp100(parts.Average());
        return new BmScore(Round2(score), LevelLabel(score), subs);
    }

    public static BmScore ComputeGuidance(IReadOnlyDictionary<string, object?> data)
    {
        double? align = ToDouble(data.GetValueOrDefault("alignment_score"));
        if (align.HasValue && double.IsFinite(align.Value) && align.Value >= 0)
        {
            double risk = Clamp100(100 - align.Value);
            return new BmScore(Round2(risk), LevelLabel(risk),
                new Dictionary<string, object?> { ["alignment"] = align.Value, ["gap"] = risk });
        }

        double? lit = ToDouble(data.GetValueOrDefault("lit_avg"));
        double? sci = ToDouble(data.GetValueOrDefault("sci_avg"));
        if (!lit.HasValue || !sci.HasValue || !double.IsFinite(lit.Value) || !double.IsFinite(sci.Value))
        {
            return new BmScore(null, null, new Dictionary<string, object?>());
        }

        double gap = Math.Abs(sci.Value - lit.Value);
        double gapRisk = Clamp100(20 + gap * 10);
        return new BmScore(Round2(gapRisk), LevelLabel(gapRisk),
            new Dictionary<string, object?> { ["lit_avg"] = lit.Value, ["sci_avg"] = sci.Value, ["gap"] = gap });
    }

    // Helpers

    private static int SumOfMaxes(Dictionary<string, Dictionary<string, int>> group) =>
        group.Values.Sum(table => table.Values.DefaultIfEmpty(0).Max());

    private static string LevelLabel(double score) =>
        score < 40 ? "منخفض" : score < 70 ? "متوسط" : "مرتفع";

    private static double Clamp100(double x) => Math.Min(Math.Max(x, 0), 100);

    internal static double Round2(double x) => Math.Round(x * 100, MidpointRounding.AwayFromZero) / 100;

    private static int Lookup(Dictionary<string, int> table, object? value) =>
        value is string s && table.TryGetValue(s, out int pts) ? pts : 0;

    private static int ScalePoints(int[] table, object? value)
    {
        // JS MOOD_POINTS[x] is undefined (→0) for non-integer x; match that.
        double? n = ToDouble(value);
        if (!n.HasValue || !double.IsFinite(n.Value) || n.Value != Math.Truncate(n.Value))
        {
            return 0;
        }

        int i = (int)n.Value;
        return i >= 0 && i < table.Length ? table[i] : 0;
    }

    private static double? ToDouble(object? value) => value switch
    {
        null => null,
        double d => d,
        float f => f,
        int i => i,
        long l => l,
        decimal m => (double)m,
        string s => ParseNumber(s),
        bool b => b ? 1 : 0,
        _ => null
    };

    /// <summary>
    /// H9: French decimal input ("12,5") must not be read as 125. Grouping spaces
    /// are stripped, then the last separator wins as the decimal point.
    /// </summary>
    private static double ParseNumber(string text)
    {
        string normalized = text
            .Replace("\u00A0", string.Empty, StringComparison.Ordinal)
            .Replace("\u202F", string.Empty, StringComparison.Ordinal)
            .Replace(" ", string.Empty, StringComparison.Ordinal)
            .Trim();
        if (normalized.Length == 0)
        {
            return double.NaN;
        }

        int comma = normalized.LastIndexOf(',');
        int dot = normalized.LastIndexOf('.');
        if (comma >= 0 && dot >= 0)
        {
            normalized = comma > dot
                ? normalized.Replace(".", string.Empty, StringComparison.Ordinal).Replace(',', '.')
                : normalized.Replace(",", string.Empty, StringComparison.Ordinal);
        }
        else if (comma >= 0)
        {
            normalized = normalized.Replace(',', '.');
        }

        return double.TryParse(normalized, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out double parsed)
            ? parsed
            : double.NaN;
    }

    private static double JsNumberOrZero(object? value)
    {
        double? n = ToDouble(value);
        return n.HasValue && double.IsFinite(n.Value) ? n.Value : 0;
    }

    private static List<string> ToList(object? value) => value switch
    {
        null => [],
        IEnumerable<string> e => e.Where(x => !string.IsNullOrEmpty(x)).ToList(),
        System.Collections.IEnumerable e => e.Cast<object?>()
            .Where(x => x is not null && x.ToString() is string s && s.Length > 0)
            .Select(x => x!.ToString()!).ToList(),
        _ => []
    };

    private static bool IsAbsent(object? value) =>
        value is null || (value is string s && s.Length == 0);

    private static IReadOnlyDictionary<string, object?> GetDict(
        IReadOnlyDictionary<string, object?> data, string key) =>
        data.GetValueOrDefault(key) is IReadOnlyDictionary<string, object?> d
            ? d
            : new Dictionary<string, object?>();
}
