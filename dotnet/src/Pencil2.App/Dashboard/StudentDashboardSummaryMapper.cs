using Pencil2.Application.Students;
using Pencil2.Contracts;

namespace Pencil2.App.Dashboard;

/// <summary>Maps the server dashboard summary onto the existing home-page snapshot.</summary>
public static class StudentDashboardSummaryMapper
{
    public static DashboardSnapshot ToSnapshot(StudentDashboardSummaryResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);

        JourneySummary summary = new(
            response.Total,
            response.Active,
            response.Sections,
            response.Levels,
            response.AveragePerSection)
        {
            NotEnrolled = response.NotEnrolled,
        };

        IReadOnlyList<LevelBreakdown> levels = response.LevelBreakdowns.Select(level => new LevelBreakdown(
            level.LevelCode,
            level.Name,
            level.Classes,
            level.TotalStudents,
            level.Males,
            level.Females,
            level.AvgPerClass,
            level.SharePercent)
        {
            ActiveStudents = level.ActiveStudents,
            NotEnrolledStudents = level.NotEnrolledStudents,
        }).ToArray();

        return new DashboardSnapshot(
            summary,
            response.Ages.Select(age => new AgeBucket(age.Age, age.Males, age.Females)).ToArray(),
            (response.Ratios ?? []).Select(ratio => new SubjectRatio(
                ratio.Subject,
                ratio.Ratio,
                ratio.FemaleRatio,
                ratio.TeacherCount,
                ratio.StudentCount,
                ratio.MaleCount,
                ratio.FemaleCount,
                ratio.SectionCount,
                ratio.SharePercent)).ToArray(),
            response.Risks.Select(risk => new RiskCohort(
                ParseRisk(risk.Level),
                risk.Label,
                risk.Note,
                risk.Value,
                risk.WidthPercent)).ToArray(),
            response.Milestones.Select(milestone => new Milestone(
                ParseMilestone(milestone.Kind),
                milestone.Title,
                milestone.Date,
                milestone.Text)
            {
                MetricsText = milestone.MetricsText,
            }).ToArray())
        {
            Males = response.Males,
            Females = response.Females,
            LevelBreakdowns = levels,
        };
    }

    private static RiskLevel ParseRisk(string level) =>
        Enum.TryParse(level, ignoreCase: false, out RiskLevel parsed)
            ? parsed
            : throw new InvalidDataException("The dashboard summary returned an unknown risk level.");

    private static MilestoneKind ParseMilestone(string kind) =>
        Enum.TryParse(kind, ignoreCase: false, out MilestoneKind parsed)
            ? parsed
            : throw new InvalidDataException("The dashboard summary returned an unknown milestone kind.");
}
