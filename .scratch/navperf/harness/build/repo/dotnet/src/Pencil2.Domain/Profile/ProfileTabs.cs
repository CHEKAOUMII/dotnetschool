// Port of js/data/student-profile-fields.js (M5): tab allowlist + size cap.
// Unknown keys are stripped on save; values must be scalars or arrays of scalars.

namespace Pencil2.Domain.Profile;

public static class ProfileTabs
{
    public const int MaxJsonLength = 16000;

    public static readonly IReadOnlyList<string> Keys = ["economic", "social", "health", "followup", "guidance"];

    public static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> Allowlist =
        new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
        {
            ["economic"] = new HashSet<string>(StringComparer.Ordinal)
            {
                "eco_status", "income_source", "family_size", "schooling_children",
                "distance_km", "transport", "support_programs", "unmet_needs", "notes"
            },
            ["social"] = new HashSet<string>(StringComparer.Ordinal)
            {
                "family_status", "parents_edu", "housing", "study_place",
                "teachers_rel", "peers_rel", "social_risks", "notes"
            },
            ["health"] = new HashSet<string>(StringComparer.Ordinal)
            {
                "health_gen", "disability", "learning_disorders", "sleep", "nutrition",
                "substances", "chronic", "treatment", "mood", "motivation", "confidence",
                "psych_symptoms", "psych_support", "psych_referral", "health_notes", "psych_notes"
            },
            ["followup"] = new HashSet<string>(StringComparer.Ordinal)
            {
                "guardian_name", "guardian_phone", "calls_count", "meetings_count",
                "last_contact", "actions_taken", "interview_notes", "plan_notes", "next_date"
            },
            ["guidance"] = new HashSet<string>(StringComparer.Ordinal)
            {
                "current_stream", "lit_arabic", "lit_french", "lit_english",
                "lit_philosophy", "lit_history", "sci_math", "sci_physics", "sci_svt",
                "lit_avg", "sci_avg", "alignment_score", "analysis_title", "analysis_body",
                "linked_from_grades", "source_subjects", "notes"
            }
        };

    public static bool IsKnownTab(string? tabKey) =>
        tabKey is not null && Allowlist.ContainsKey(tabKey);
}
