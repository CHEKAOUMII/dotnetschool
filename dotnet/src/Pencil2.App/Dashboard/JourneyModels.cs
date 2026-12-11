// Home page ("index.html" → Student Journey bento) data contract. Mirrors the
// Electron renderer's sjAgeBars / sjSubjectRatioBars / sjRiskData / milestones.
using Pencil2.Application.Students;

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

public sealed record AgeBucket(
    int Age, int Males, int Females, int RiskCount = 0, int CriticalCount = 0);

/// <summary>Students and teacher assignments for one subject (student share, gender split, and students-per-teacher).</summary>
public sealed record SubjectRatio(
    string Subject,
    int Ratio,
    int FemaleRatio,
    int TeacherCount,
    int StudentCount = 0,
    int MaleStudents = 0,
    int FemaleStudents = 0,
    int SectionCount = 0,
    int StudentSharePercent = 0);

public sealed record RiskCohort(RiskLevel Level, string Label, string Note, int Value, int WidthPercent)
{
    public bool IsAgeRisk { get; init; }
    public int WithinCompulsoryAgeCount { get; init; }
    public string LevelLabel => Level switch
    {
        RiskLevel.Critical => "حرج",
        RiskLevel.Warning => "تحذير",
        RiskLevel.Monitor => "متابعة",
        RiskLevel.Stable => "مستقر",
        _ => string.Empty,
    };

    public bool IsZero => Value == 0;

    public RiskLevel EffectiveLevel => Value == 0 && (Level is RiskLevel.Critical or RiskLevel.Warning)
        ? RiskLevel.Monitor
        : Level;

    public string DisplayNote
    {
        get
        {
            if (IsAgeRisk && Value == 0)
            {
                return "لا توجد حالات خطر بسبب السن أو التكرار المرصود.";
            }

            return Value == 0 ? Level switch
            {
                RiskLevel.Critical => "صفر حالة انقطاع — استقرار تام",
                RiskLevel.Warning => "جميع المسجلين التحقوا بأقسامهم (100%)",
                RiskLevel.Monitor => "لا توجد حركات مغادرة مسجلة حالياً",
                RiskLevel.Stable => "استقرار في بنية الأقسام هذا الموسم",
                _ => Note,
            } : Note;
        }
    }
}

public sealed record Milestone(MilestoneKind Kind, string Title, string Date, string Text)
{
    public string StatusLabel => Kind switch
    {
        MilestoneKind.Success => "مكتمل بنجاح",
        MilestoneKind.Primary => "المرحلة الحالية",
        MilestoneKind.Danger => "محطة قادمة",
        _ => string.Empty,
    };

    public string MetricsText { get; init; } = string.Empty;
}

public sealed record LevelBreakdown(
    string LevelCode,
    string Name,
    int Classes,
    int TotalStudents,
    int Males,
    int Females,
    double AvgPerClass,
    int SharePercent,
    IReadOnlyList<AgeBucket>? Ages = null,
    IReadOnlyList<SubjectRatio>? Ratios = null,
    string? CanonicalLevelKey = null,
    double? AverageAge = null,
    int? ExpectedAge = null,
    int OverAgeRiskCount = 0,
    int OverAgeCriticalCount = 0,
    int AtRiskWithinCompulsoryAgeCount = 0,
    int MissingBirthDateCount = 0,
    double RiskRatePercent = 0)
{
    public required int ActiveStudents { get; init; }
    public required int NotEnrolledStudents { get; init; }
}

public sealed record JourneySummary(int Total, int Active, int Sections, int Levels, int AveragePerSection)
{
    public int NotEnrolled { get; init; }
}

public sealed record DashboardSnapshot(
    JourneySummary Summary,
    IReadOnlyList<AgeBucket> Ages,
    IReadOnlyList<SubjectRatio> Ratios,
    IReadOnlyList<RiskCohort> Risks,
    IReadOnlyList<Milestone> Milestones)
{
    public IReadOnlyList<LevelBreakdown> LevelBreakdowns { get; init; } = [];
    public int Males { get; init; }
    public int Females { get; init; }
    public AgeRiskCohortSnapshot? AgeRiskCohort { get; init; }
}

public interface IDashboardQuery
{
    Task<DashboardSnapshot> GetSnapshotAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default);
}
