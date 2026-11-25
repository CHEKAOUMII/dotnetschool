using Pencil2.App.Common.Mvvm;
using Pencil2.Application.Profile;

namespace Pencil2.App.StudentProfile.Tabs;

public sealed class GuidanceTabViewModel : ProfileTabViewModel
{
    private bool _linkingGrades;

    public GuidanceTabViewModel(ICommandErrorSink? errorSink = null) : base("guidance", errorSink)
    {
        PropertyChanged += (_, e) => ClearEditedSource(e.PropertyName);
    }

    public string? CurrentStream
    {
        get => Text("current_stream");
        set => SetText("current_stream", value, nameof(CurrentStream));
    }

    public string? AnalysisTitle
    {
        get => Text("analysis_title");
        set => SetText("analysis_title", value, nameof(AnalysisTitle));
    }

    public string? AnalysisBody
    {
        get => Text("analysis_body");
        set => SetText("analysis_body", value, nameof(AnalysisBody));
    }

    public string? Notes
    {
        get => Text("notes");
        set => SetText("notes", value, nameof(Notes));
    }

    public double? LitArabic
    {
        get => Number("lit_arabic");
        set => SetNumber("lit_arabic", value, nameof(LitArabic));
    }

    public double? LitFrench
    {
        get => Number("lit_french");
        set => SetNumber("lit_french", value, nameof(LitFrench));
    }

    public double? LitEnglish
    {
        get => Number("lit_english");
        set => SetNumber("lit_english", value, nameof(LitEnglish));
    }

    public double? LitPhilosophy
    {
        get => Number("lit_philosophy");
        set => SetNumber("lit_philosophy", value, nameof(LitPhilosophy));
    }

    public double? LitHistory
    {
        get => Number("lit_history");
        set => SetNumber("lit_history", value, nameof(LitHistory));
    }

    public double? SciMath
    {
        get => Number("sci_math");
        set => SetNumber("sci_math", value, nameof(SciMath));
    }

    public double? SciPhysics
    {
        get => Number("sci_physics");
        set => SetNumber("sci_physics", value, nameof(SciPhysics));
    }

    public double? SciSvt
    {
        get => Number("sci_svt");
        set => SetNumber("sci_svt", value, nameof(SciSvt));
    }

    public double? LitAvg
    {
        get => Number("lit_avg");
        set => SetNumber("lit_avg", value, nameof(LitAvg));
    }

    public double? SciAvg
    {
        get => Number("sci_avg");
        set => SetNumber("sci_avg", value, nameof(SciAvg));
    }

    public double? AlignmentScore
    {
        get => Number("alignment_score");
        set => SetNumber("alignment_score", value, nameof(AlignmentScore));
    }

    public double? LinkedFromGrades
    {
        get => Number("linked_from_grades");
        set => SetNumber("linked_from_grades", value, nameof(LinkedFromGrades));
    }

    public IReadOnlyList<string> SourceSubjects
    {
        get => StringList("source_subjects");
        set => SetStringList("source_subjects", value, nameof(SourceSubjects));
    }
    public void FillFromGrades(IReadOnlyDictionary<string, double> annualAverages, string? section, bool overwrite)
    {
        _linkingGrades = true;
        try
        {
            var matches = GuidanceAnalysis.MatchSubjects(annualAverages);
            var sources = overwrite ? new List<string>() : SourceSubjects.ToList();
            foreach ((string key, GuidanceSubjectMatch match) in matches)
            {
                if (!overwrite && GetGrade(key).HasValue)
                {
                    continue;
                }
                SetGrade(key, match.Average);
                string sourceKey = SourceId(key) + ":";
                sources.RemoveAll(source => source.StartsWith(sourceKey, StringComparison.Ordinal));
                sources.Add(sourceKey + match.Subject);
            }
            if (overwrite)
            {
                foreach (string key in GradeKeys.Where(key => !matches.ContainsKey(key)))
                {
                    SetGrade(key, null);
                }
            }
            string? suggested = GuidanceAnalysis.StreamForSection(section);
            if (overwrite || string.IsNullOrWhiteSpace(CurrentStream))
            {
                CurrentStream = suggested;
            }
            SourceSubjects = sources;
            LinkedFromGrades = sources.Count > 0 ? 1 : 0;
        }
        finally
        {
            _linkingGrades = false;
        }
    }

    private void ClearEditedSource(string? property)
    {
        if (_linkingGrades)
        {
            return;
        }
        string? key = property switch
        {
            nameof(LitArabic) => "lit_arabic", nameof(LitFrench) => "lit_french", nameof(LitEnglish) => "lit_english",
            nameof(LitPhilosophy) => "lit_philosophy", nameof(LitHistory) => "lit_history", nameof(SciMath) => "sci_math",
            nameof(SciPhysics) => "sci_physics", nameof(SciSvt) => "sci_svt", _ => null,
        };
        if (key is null)
        {
            return;
        }
        string prefix = SourceId(key) + ":";
        string[] remaining = SourceSubjects.Where(source => !source.StartsWith(prefix, StringComparison.Ordinal)).ToArray();
        if (remaining.Length != SourceSubjects.Count)
        {
            SourceSubjects = remaining;
            LinkedFromGrades = remaining.Length > 0 ? 1 : 0;
        }
    }

    public GuidanceResult UpdateAnalysis(string? cycle)
    {
        var values = GradeKeys.ToDictionary(key => key, GetGrade, StringComparer.Ordinal);
        GuidanceResult result = GuidanceAnalysis.Analyze(cycle, CurrentStream, values);
        LitAvg = result.LiteraryAverage;
        SciAvg = result.ScienceAverage;
        AlignmentScore = result.AlignmentScore;
        AnalysisTitle = result.Title;
        AnalysisBody = result.Body;
        return result;
    }

    private static readonly string[] GradeKeys = ["lit_arabic", "lit_french", "lit_english", "lit_philosophy", "lit_history", "sci_math", "sci_physics", "sci_svt"];

    private double? GetGrade(string key) => key switch
    {
        "lit_arabic" => LitArabic, "lit_french" => LitFrench, "lit_english" => LitEnglish,
        "lit_philosophy" => LitPhilosophy, "lit_history" => LitHistory, "sci_math" => SciMath,
        "sci_physics" => SciPhysics, "sci_svt" => SciSvt, _ => throw new ArgumentOutOfRangeException(nameof(key)),
    };

    private void SetGrade(string key, double? grade)
    {
        switch (key)
        {
            case "lit_arabic": LitArabic = grade; break;
            case "lit_french": LitFrench = grade; break;
            case "lit_english": LitEnglish = grade; break;
            case "lit_philosophy": LitPhilosophy = grade; break;
            case "lit_history": LitHistory = grade; break;
            case "sci_math": SciMath = grade; break;
            case "sci_physics": SciPhysics = grade; break;
            case "sci_svt": SciSvt = grade; break;
            default: throw new ArgumentOutOfRangeException(nameof(key));
        }
    }

    private static string SourceId(string key) => key switch
    {
        "lit_arabic" => "bm-guide-ar", "lit_french" => "bm-guide-fr", "lit_english" => "bm-guide-en",
        "lit_philosophy" => "bm-guide-philo", "lit_history" => "bm-guide-hg", "sci_math" => "bm-guide-math",
        "sci_physics" => "bm-guide-pc", "sci_svt" => "bm-guide-svt", _ => throw new ArgumentOutOfRangeException(nameof(key)),
    };
}
