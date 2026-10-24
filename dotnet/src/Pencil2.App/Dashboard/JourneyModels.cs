// Home page ("index.html" → Student Journey bento) data contract. Mirrors the
// Electron renderer's sjAgeBars / sjSubjectRatioBars / sjRiskData / milestones.
namespace Pencil2.App.Dashboard;

public enum RiskLevel
{
    Critical,
    Warning,
    Monitor,
    Stable,
}

public enum MilestoneKind
{
    Success,
    Primary,
    Danger,
}

public sealed record AgeBucket(int Age, int Males, int Females);

/// <summary>Students-per-teacher for one subject (total and female share).</summary>
public sealed record SubjectRatio(string Subject, int Ratio, int FemaleRatio, int TeacherCount);

public sealed record RiskCohort(RiskLevel Level, string Label, string Note, int Value, int WidthPercent)
{
    public string LevelLabel => Level switch
    {
        RiskLevel.Critical => "حرج",
        RiskLevel.Warning => "تحذير",
        RiskLevel.Monitor => "متابعة",
        RiskLevel.Stable => "مستقر",
        _ => string.Empty,
    };
}

public sealed record Milestone(MilestoneKind Kind, string Title, string Date, string Text);

public sealed record JourneySummary(int Total, int Active, int Sections, int Levels, int AveragePerSection);

public sealed record DashboardSnapshot(
    JourneySummary Summary,
    IReadOnlyList<AgeBucket> Ages,
    IReadOnlyList<SubjectRatio> Ratios,
    IReadOnlyList<RiskCohort> Risks,
    IReadOnlyList<Milestone> Milestones);

public interface IDashboardQuery
{
    Task<DashboardSnapshot> GetSnapshotAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default);
}
