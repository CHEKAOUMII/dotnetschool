// Exact port of js/student-risk.js computeStudentRisk (M5).
// Two layers; final classification is the WORST of the two.
// Golden fixtures: run the original JS via GoldenGen and compare exactly.
// Numeric note: JS Math.round rounds half up -> MidpointRounding.AwayFromZero.

using System.Globalization;
using Pencil2.Domain.Profile;

namespace Pencil2.Application.Profile;

public static class StudentRiskEngine
{
    private static readonly string[] RiskFamilyStatuses = ["divorced", "widow", "absent"];
    private static readonly string[] FragileStatuses = ["poor", "vpoor"];
    private static readonly string[] SupportPrograms = ["tayssir", "scholarship", "boarding", "meal", "transport"];

    internal static double Round2(double x) => Math.Round(x * 100, MidpointRounding.AwayFromZero) / 100;

    // JS number-to-string uses '.' decimals; force invariant culture for golden parity.
    private static string Fmt(double x) => x.ToString(CultureInfo.InvariantCulture);
    private static double Clamp100(double x) => Math.Max(0, Math.Min(100, x));

    private static bool IsNum(double? x) => x.HasValue && double.IsFinite(x.Value);

    public static RiskAssessment Compute(RiskInputs inputs, RiskConfig? config = null)
    {
        inputs ??= new RiskInputs();
        config ??= RiskConfig.Default;

        var a = ComputeAcademic(inputs, config);
        var b = ComputeAbsence(inputs, config);
        var c = ComputeSocial(inputs, config);
        var d = ComputeEconomic(inputs, config);
        var e = ComputeHealth(inputs, config);

        // Layer 1: worst-wins across criteria that have data.
        var criteria = new List<RiskCriterion>
        {
            new("A", "النتائج الدراسية", a.Level, a.Detail),
            new("B", "الغياب والمواظبة", b.Level, b.Detail),
            new("C", "الجانب الاجتماعي", c.Level, c.Detail),
            new("D", "الجانب الاقتصادي", d.Level, d.Detail),
            new("E", "الصحي والنفسي", e.Level, e.Detail),
        };
        if (inputs.AgeOverLevel is { EvaluatedLevel: { } ageLevel } ageInput)
        {
            criteria.Add(new("AGE", "تجاوز السن / التكرار", ageLevel, ageInput.Detail));
        }
        var present = criteria.Where(x => x.Level.HasValue).Select(x => x.Level!.Value).ToList();
        var layer1Level = present.Count > 0 ? present.Max() : RiskLevel.Normal;

        // Guidance contributes only when a stream and its live alignment are available.
        bool guidanceApplies = inputs.Guidance.Applicable && IsNum(inputs.Guidance.AlignmentScore)
            && !string.IsNullOrWhiteSpace(inputs.Guidance.Stream);
        double baseWeight = config.WeightA + config.WeightB + config.WeightC + config.WeightD + config.WeightE;
        double scale = guidanceApplies ? 1 : (baseWeight > 0 ? 1 / baseWeight : 0);
        double wa = config.WeightA * scale;
        double wb = config.WeightB * scale;
        double wc = config.WeightC * scale;
        double wd = config.WeightD * scale;
        double we = config.WeightE * scale;
        double wf = guidanceApplies ? config.WeightF : 0;
        double guidanceScore = guidanceApplies ? Clamp100(100 - inputs.Guidance.AlignmentScore!.Value) : 0;
        RiskLevel? guidanceLevel = guidanceApplies ? CompositeLevel(guidanceScore, config) : null;
        double composite = Round2(wa * a.Score + wb * b.Score + wc * c.Score + wd * d.Score + we * e.Score + wf * guidanceScore);
        RiskLevel layer2Level = CompositeLevel(composite, config);
        var finalLevel = (RiskLevel)Math.Max((int)layer1Level, (int)layer2Level);
        var guidance = new RiskAxisScore(Round2(guidanceScore), wf, guidanceLevel,
            guidanceApplies ? $"نسبة الانسجام {Fmt(Round2(Clamp100(inputs.Guidance.AlignmentScore!.Value)))}%" : "غير منطبق");
        var layer2 = new RiskLayer2(composite, layer2Level, RiskLevelLabels.Label(layer2Level),
            WithWeight(a, wa), WithWeight(b, wb), WithWeight(c, wc), WithWeight(d, wd), WithWeight(e, we), guidance);

        return new RiskAssessment(
            new RiskLayer1(layer1Level, RiskLevelLabels.Label(layer1Level), criteria),
            layer2,
            new RiskFinal(finalLevel, RiskLevelLabels.Label(finalLevel), composite),
            RecommendationFor(finalLevel));
    }

    private static RiskLevel CompositeLevel(double score, RiskConfig config) =>
        score >= config.CompositeCriticalFrom ? RiskLevel.Critical
        : score >= config.CompositeRiskFrom ? RiskLevel.Risk : RiskLevel.Normal;

    private static RiskAxisScore WithWeight((RiskLevel? Level, double Score, string Detail) axis, double weight) =>
        new(Round2(axis.Score), weight, axis.Level, axis.Detail);

    private static (RiskLevel? Level, double Score, string Detail) ComputeAcademic(RiskInputs inputs, RiskConfig cfg)
    {
        double? avg = IsNum(inputs.GeneralAverage) ? inputs.GeneralAverage : null;
        var subjects = inputs.SubjectAverages.Where(x => double.IsFinite(x)).ToList();

        RiskLevel? avgLevel = null;
        double? avgScore = null;
        if (avg.HasValue)
        {
            avgLevel = avg < cfg.AvgCritical ? RiskLevel.Critical
                : avg < cfg.AvgRisk ? RiskLevel.Risk
                : RiskLevel.Normal;
            avgScore = avg >= cfg.AvgRisk ? 0 : Clamp100((cfg.AvgRisk - avg.Value) / cfg.AvgRisk * 100);
        }

        double? pct = null;
        RiskLevel? pctLevel = null;
        if (subjects.Count > 0)
        {
            int below = subjects.Count(x => x < cfg.SubjPassMark);
            pct = (double)below / subjects.Count * 100;
            pctLevel = pct >= cfg.SubjPctCritical ? RiskLevel.Critical
                : pct >= cfg.SubjPctRisk ? RiskLevel.Risk
                : RiskLevel.Normal;
        }

        var levels = new[] { avgLevel, pctLevel }.Where(x => x.HasValue).Select(x => x!.Value).ToList();
        RiskLevel? level = levels.Count > 0 ? levels.Max() : null;

        var parts = new List<double>();
        if (avgScore.HasValue)
        {
            parts.Add(avgScore.Value);
        }

        if (pct.HasValue)
        {
            parts.Add(pct.Value);
        }

        double score = parts.Count > 0 ? parts.Average() : 0;

        string detail = avg.HasValue ? "المعدل " + Fmt(Round2(avg.Value)) : "لا معدل";
        if (pct.HasValue)
        {
            detail += $" · مواد دون {Fmt(cfg.SubjPassMark)}: {Fmt(Math.Round(pct.Value, MidpointRounding.AwayFromZero))}%";
        }

        return (level, Clamp100(score), detail);
    }

    private static (RiskLevel? Level, double Score, string Detail) ComputeAbsence(RiskInputs inputs, RiskConfig cfg)
    {
        double unjustified = double.IsFinite(inputs.UnjustifiedHours) ? Math.Max(0, inputs.UnjustifiedHours) : 0;
        double penalties = double.IsFinite(inputs.DisciplinePenalties) ? Math.Max(0, inputs.DisciplinePenalties) : 0;
        double? scheduled = IsNum(inputs.ScheduledHours) && inputs.ScheduledHours!.Value > 0
            ? inputs.ScheduledHours : null;

        double absScore;
        string rateNote;
        if (scheduled.HasValue)
        {
            double rate = unjustified / scheduled.Value * 100;
            absScore = Clamp100(rate * cfg.RateGain);
            rateNote = "نسبة غياب غير مبرر " + Fmt(Round2(rate)) + "%";
        }
        else
        {
            absScore = Clamp100(unjustified / cfg.SaturationHours * 100);
            rateNote = Fmt(unjustified) + " ساعة غير مبررة (تقدير)";
        }

        double discScore = Clamp100(penalties * cfg.DisciplineGain);
        double score = cfg.AbsenceWeight * absScore + cfg.DisciplineWeight * discScore;

        var absLevel = unjustified >= cfg.CriticalHours ? RiskLevel.Critical
            : unjustified >= cfg.RiskHours ? RiskLevel.Risk
            : RiskLevel.Normal;
        var discLevel = penalties >= 3 ? RiskLevel.Critical
            : penalties >= 1 ? RiskLevel.Risk
            : RiskLevel.Normal;

        string detail = rateNote + (penalties != 0 ? $" · {Fmt(penalties)} عقوبات" : "");
        return ((RiskLevel)Math.Max((int)absLevel, (int)discLevel), Clamp100(score), detail);
    }

    private static (RiskLevel Level, double Score) RatioAxis(int presentCount, int catalogSize, RiskConfig cfg)
    {
        int count = Math.Max(0, presentCount);
        int size = Math.Max(1, catalogSize);
        double score = Clamp100((double)count / size * 100);
        var level = count >= cfg.SocialCriticalFrom ? RiskLevel.Critical
            : count >= cfg.SocialRiskFrom ? RiskLevel.Risk
            : RiskLevel.Normal;
        return (level, score);
    }

    private static (RiskLevel? Level, double Score, string Detail) ComputeSocial(RiskInputs inputs, RiskConfig cfg)
    {
        var s = inputs.Social;
        var factors = new List<string>(s.Risks);
        if (s.FamilyStatus is not null && RiskFamilyStatuses.Contains(s.FamilyStatus))
        {
            factors.Add("family_status");
        }

        if (IsNum(s.DistanceKm) && s.DistanceKm!.Value > cfg.FarDistanceKm)
        {
            factors.Add("far_distance");
        }

        var (level, score) = RatioAxis(factors.Count, cfg.SocialCatalogSize, cfg);
        return (level, score, factors.Count > 0 ? $"{factors.Count} عوامل اجتماعية" : "لا عوامل مسجلة");
    }

    private static (RiskLevel? Level, double Score, string Detail) ComputeEconomic(RiskInputs inputs, RiskConfig cfg)
    {
        var e = inputs.Economic;
        bool fragile = e.Status is not null && FragileStatuses.Contains(e.Status);
        bool support = e.SupportPrograms.Any(p => SupportPrograms.Contains(p));
        int unmet = e.UnmetNeeds.Count;

        RiskLevel level = fragile switch
        {
            true when !support => RiskLevel.Critical,
            true => RiskLevel.Risk,
            _ => RiskLevel.Normal
        };

        int factors = 0;
        if (fragile)
        {
            factors++;
        }

        if (fragile && !support)
        {
            factors++;
        }

        if (e.IncomeSource == "none")
        {
            factors++;
        }

        factors += Math.Min(unmet, 3);

        double score = Clamp100((double)factors / Math.Max(1, cfg.EconomicCatalogSize) * 100);
        string detail = fragile ? "وضع هش" + (support ? " مع دعم" : " بدون دعم") : "وضع اقتصادي عادي";
        if (unmet > 0)
        {
            detail += $" · {unmet} احتياجات غير مغطاة";
        }

        return (level, score, detail);
    }

    private static (RiskLevel? Level, double Score, string Detail) ComputeHealth(RiskInputs inputs, RiskConfig cfg)
    {
        var h = inputs.Health;
        int psych = h.PsychSymptoms.Count;
        int disorders = h.LearningDisorders.Count;
        int substances = h.Substances.Count;
        bool badHealth = h.HealthGen == "bad";
        bool disabled = h.Disability == "yes";

        bool hasProblem = badHealth || disabled || substances > 0
            || psych >= cfg.PsychSymptomsForProblem
            || disorders >= cfg.LearningDisordersForProblem;
        bool monitored = h.Treatment == "yes" || h.PsychSupport == "yes";

        RiskLevel level = hasProblem switch
        {
            true when !monitored => RiskLevel.Critical,
            true => RiskLevel.Risk,
            _ => RiskLevel.Normal
        };

        int factors = 0;
        if (badHealth)
        {
            factors++;
        }

        if (disabled)
        {
            factors++;
        }

        if (substances > 0)
        {
            factors++;
        }

        factors += Math.Min(psych, 3);
        if (disorders > 0)
        {
            factors++;
        }

        if (h.PsychReferral == "yes")
        {
            factors++;
        }

        double score = Clamp100((double)factors / Math.Max(1, cfg.HealthCatalogSize) * 100);
        string detail = hasProblem
            ? "مشكل صحي/نفسي" + (monitored ? " متابَع" : " بدون متابعة")
            : "لا مشاكل صحية مؤثرة";

        return (level, score, detail);
    }

    private static string RecommendationFor(RiskLevel level) => level switch
    {
        RiskLevel.Critical => "تدخل فوري مطلوب: اجتماع عاجل مع الأسرة، إحالة للمرشد التربوي والأخصائي النفسي، ووضع خطة فردية للدعم.",
        RiskLevel.Risk => "متابعة أسبوعية، التواصل مع الأسرة، تفعيل دعم تربوي داخل المؤسسة، ورصد التطورات.",
        _ => "الوضع تحت السيطرة. متابعة دورية شهرية مع تعزيز الإيجابيات."
    };
}
