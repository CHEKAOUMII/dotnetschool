using Pencil2.Domain.Profile;

namespace Pencil2.Application.Profile;

public static class RiskInputsBuilder
{
    public static RiskInputs Build(StudentProfileDto? profile, RiskSocialInputs social, RiskEconomicInputs economic,
        RiskHealthInputs health, GuidanceResult? guidance) => new()
    {
        GeneralAverage = profile?.Averages?.General,
        SubjectAverages = profile?.SubjectAverages.Values.ToArray() ?? [],
        JustifiedHours = profile?.JustifiedHours ?? 0,
        UnjustifiedHours = profile?.UnjustifiedHours ?? 0,
        Social = social,
        Economic = economic,
        Health = health,
        Guidance = new RiskGuidanceInputs(guidance?.Applicable == true, guidance?.AlignmentScore, guidance?.Stream),
    };

    public static IReadOnlyList<string> ActiveFlags(RiskInputs inputs, RiskAssessment assessment)
    {
        List<string> flags = [];
        if (inputs.Economic.Status is "poor" or "vpoor")
        {
            flags.Add("economic_fragile");
        }
        if (inputs.Social.Risks.Any(risk => risk is "domestic_violence" or "neglect" or "harassment"))
        {
            flags.Add("family_issues");
        }
        if (inputs.Health.PsychSymptoms.Count >= 2)
        {
            flags.Add("psych_symptoms");
        }
        if (inputs.Health.HealthGen == "bad" || inputs.Health.LearningDisorders.Count >= 2)
        {
            flags.Add("health_issues");
        }
        if (assessment.Layer1.Criteria.Any(x => x.Key == "B" && x.Level >= RiskLevel.Risk))
        {
            flags.Add("excessive_absence");
        }
        if (assessment.Layer1.Criteria.Any(x => x.Key == "A" && x.Level >= RiskLevel.Risk))
        {
            flags.Add("low_grades");
        }
        if (assessment.Layer2.F.Level >= RiskLevel.Risk)
        {
            flags.Add("guidance_mismatch");
        }
        return flags;
    }
}
