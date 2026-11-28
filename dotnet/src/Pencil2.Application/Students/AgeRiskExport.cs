using System.Globalization;
using Pencil2.Domain.Profile;
using Pencil2.Domain.Students;

namespace Pencil2.Application.Students;

public sealed record AgeRiskExportRequest(
    string SchoolYear,
    string CycleCode,
    string CycleLabel,
    IReadOnlyDictionary<string, string> AppliedFilters,
    LevelAgePolicy Policy,
    IReadOnlyList<AgeRiskStudent> Rows,
    string OutputPath);

public interface IAgeRiskExcelExporter
{
    Task ExportAsync(AgeRiskExportRequest request, CancellationToken ct = default);
}

public static class AgeRiskReportText
{
    public const string RepetitionUnavailable = "غير متاح";

    public static string DescribeThresholds(LevelAgePolicy policy) =>
        $"الفارق العمري: خطر +{policy.RiskGapYears}، حرج +{policy.CriticalGapYears} · "
        + $"إجمالي التكرار: خطر {policy.RepetitionRiskCount}، حرج {policy.RepetitionCriticalCount} · "
        + $"التكرار بالمستوى الحالي: حرج {policy.CurrentLevelCriticalRepetitions} · "
        + $"حد الإبلاغ: {policy.CompulsorySchoolingMaxAge} سنة";

    public static AgeRiskStudent FromUnevaluatedRosterRow(StudentDto student)
    {
        StudentStatus status = StudentStatusCodes.Parse(student.Status);
        DateOnly? birthDate = DateOnly.TryParseExact(
            student.BirthDate,
            "yyyy-MM-dd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out DateOnly parsed)
                ? parsed
                : null;
        Student row = new()
        {
            Code = student.Code,
            FullName = student.FullName,
            Gender = student.Gender,
            BirthDate = birthDate,
            Section = student.Section,
            Level = student.Level,
            SchoolYear = student.SchoolYear,
            CycleCode = student.CycleCode,
            Status = status,
        };
        string? canonical = EducationLevelStageResolver.Canonicalize(
            student.Level, student.CycleCode);
        StudentAgeEvaluation evaluation = new(
            canonical, null, false, null, null, CompulsorySchoolingStatus.Unknown,
            false, 0, 0, null, null, null,
            "خارج نطاق الخطر النشط أو بيانات السن/التكرار غير متاحة");
        return new AgeRiskStudent(row, evaluation);
    }
}

public static class StudentAgeRiskFilter
{
    public static bool Matches(
        StudentAgeEvaluation evaluation,
        string filter) => filter switch
    {
        "risk" => evaluation.FinalRiskLevel == RiskLevel.Risk,
        "critical" => evaluation.FinalRiskLevel == RiskLevel.Critical,
        "risk_or_critical" =>
            evaluation.FinalRiskLevel is RiskLevel.Risk or RiskLevel.Critical,
        "within_compulsory_at_risk" =>
            evaluation.FinalRiskLevel is RiskLevel.Risk or RiskLevel.Critical
            && evaluation.CompulsoryStatus == CompulsorySchoolingStatus.WithinCompulsoryAge,
        _ => true,
    };
}
