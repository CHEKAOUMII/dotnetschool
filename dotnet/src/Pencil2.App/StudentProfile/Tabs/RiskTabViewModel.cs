using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Pencil2.Application.Profile;
using Pencil2.Domain.Profile;

namespace Pencil2.App.StudentProfile.Tabs;

public sealed record RiskAxisRow(string Key, string Label, double Score, double Weight, RiskLevel? Level, string Detail);
public sealed record RiskFlag(string Key, string Label);

public sealed class RiskTabViewModel : ObservableObject
{
    private double _score;
    private RiskLevel _level;
    private string _levelLabel = string.Empty;
    private string _recommendation = string.Empty;
    private RiskAxisRow? _triggeringAxis;
    private RiskCriterion? _ageCriterion;
    private bool _preliminary;
    private string? _snapshotError;

    public double Score { get => _score; private set => SetProperty(ref _score, value); }
    public RiskLevel Level { get => _level; private set => SetProperty(ref _level, value); }
    public string LevelLabel { get => _levelLabel; private set => SetProperty(ref _levelLabel, value); }
    public string Recommendation { get => _recommendation; private set => SetProperty(ref _recommendation, value); }
    public RiskAxisRow? TriggeringAxis { get => _triggeringAxis; private set => SetProperty(ref _triggeringAxis, value); }
    public RiskCriterion? AgeCriterion
    {
        get => _ageCriterion;
        private set
        {
            if (SetProperty(ref _ageCriterion, value))
            {
                OnPropertyChanged(nameof(HasAgeCriterion));
            }
        }
    }
    public bool HasAgeCriterion => AgeCriterion is not null;
    public bool Preliminary { get => _preliminary; private set => SetProperty(ref _preliminary, value); }
    public string? SnapshotError { get => _snapshotError; set => SetProperty(ref _snapshotError, value); }
    public ObservableCollection<RiskAxisRow> Axes { get; } = [];
    public ObservableCollection<RiskFlag> Flags { get; } = [];
    public bool HasFlags => Flags.Count > 0;

    public void Update(RiskInputs inputs, RiskAssessment assessment, bool preliminary)
    {
        Score = assessment.Final.Score;
        Level = assessment.Final.Level;
        LevelLabel = assessment.Final.Label;
        Preliminary = preliminary;
        AgeCriterion = assessment.Layer1.Criteria.FirstOrDefault(criterion => criterion.Key == "AGE");
        Axes.Clear();
        AddAxis("A", "النتائج الدراسية", assessment.Layer2.A);
        AddAxis("B", "الغياب والمواظبة", assessment.Layer2.B);
        AddAxis("C", "الجانب الاجتماعي", assessment.Layer2.C);
        AddAxis("D", "الجانب الاقتصادي", assessment.Layer2.D);
        AddAxis("E", "الصحي والنفسي", assessment.Layer2.E);
        AddAxis("F", "التوجيه", assessment.Layer2.F);
        TriggeringAxis = Axes.Where(axis => axis.Level.HasValue)
            .OrderByDescending(axis => axis.Level).ThenByDescending(axis => axis.Score).FirstOrDefault();
        Recommendation = assessment.Recommendation;
        if (TriggeringAxis is { Key: "F", Level: >= RiskLevel.Risk })
        {
            Recommendation += " راجع مدى ملاءمة الشعبة الحالية لنتائج التلميذ.";
        }
        Flags.Clear();
        foreach (string flag in RiskInputsBuilder.ActiveFlags(inputs, assessment))
        {
            Flags.Add(new RiskFlag(flag, FlagLabel(flag)));
        }
        if (AgeCriterion is { Level: RiskLevel.Risk or RiskLevel.Critical } age)
        {
            Flags.Add(new RiskFlag(age.Key, age.Label));
        }
        OnPropertyChanged(nameof(HasFlags));
    }

    private void AddAxis(string key, string label, RiskAxisScore axis) =>
        Axes.Add(new RiskAxisRow(key, label, axis.Score, axis.Weight, axis.Level, axis.Detail));

    private static string FlagLabel(string key) => key switch
    {
        "economic_fragile" => "وضع اقتصادي هش", "family_issues" => "مشاكل أسرية",
        "psych_symptoms" => "أعراض نفسية", "health_issues" => "مشاكل صحية",
        "excessive_absence" => "غياب مفرط", "low_grades" => "نقط ضعيفة جداً",
        "guidance_mismatch" => "عدم انسجام التوجيه", _ => key,
    };
}
