// Real adapter for the home page: age/gender distribution, summary and risk
// cohorts come from the students store. The students-per-teacher chart needs the
// teachers/timetable ports (not built yet), so it stays empty rather than faked.
using Pencil2.Application.Students;
using Pencil2.Domain.Students;

namespace Pencil2.App.Dashboard;

public sealed class StudentDashboardQuery : IDashboardQuery
{
    private readonly IStudentRepository _students;
    private readonly TimeProvider _clock;

    public StudentDashboardQuery(IStudentRepository students, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(students);
        _students = students;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<DashboardSnapshot> GetSnapshotAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        IReadOnlyList<Student> rows = await _students.ListByYearAsync(schoolYear, cycleCode, ct).ConfigureAwait(false);
        MovementStats movements = await _students.GetMovementStatsAsync(schoolYear, cycleCode, ct).ConfigureAwait(false);

        int total = rows.Count;
        int dropouts = rows.Count(s => s.Status == StudentStatus.Dropout);
        int notEnrolled = rows.Count(s => s.Status == StudentStatus.NotEnrolled);
        int expelled = rows.Count(s => s.Status == StudentStatus.Expelled);

        int sections = rows.Select(s => s.Section?.Trim()).Where(s => !string.IsNullOrEmpty(s)).Distinct().Count();
        int levels = rows.Select(s => s.Level?.Trim()).Where(s => !string.IsNullOrEmpty(s)).Distinct().Count();
        int active = Math.Max(total - dropouts - notEnrolled - expelled, 0);
        int average = sections > 0 ? (int)Math.Round(total / (double)sections, MidpointRounding.AwayFromZero) : 0;

        int males = rows.Count(s => IsMale(s.Gender));
        int females = Math.Max(total - males, 0);

        List<LevelBreakdown> levelBreakdowns = BuildLevelBreakdowns(rows, total);

        return new DashboardSnapshot(
            new JourneySummary(total, active, sections, levels, average),
            BuildAges(rows),
            [],
            BuildRisks(total, dropouts, notEnrolled, movements),
            BuildMilestones(schoolYear, total, sections))
        {
            Males = males,
            Females = females,
            LevelBreakdowns = levelBreakdowns,
        };
    }

    private List<LevelBreakdown> BuildLevelBreakdowns(IReadOnlyList<Student> rows, int total)
    {
        return rows
            .Where(s => !string.IsNullOrEmpty(s.Level?.Trim()))
            .GroupBy(s => s.Level!.Trim())
            .OrderBy(g => g.Key)
            .Select(g =>
            {
                string key = g.Key;
                string name = key switch
                {
                    "1" => "الأولى ثانوي إعدادي",
                    "2" => "الثانية ثانوي إعدادي",
                    "3" => "الثالثة ثانوي إعدادي",
                    _ => "المستوى " + key,
                };

                int classes = g.Select(s => s.Section?.Trim()).Where(s => !string.IsNullOrEmpty(s)).Distinct().Count();
                int totalStudents = g.Count();
                int levelMales = g.Count(s => IsMale(s.Gender));
                int levelFemales = Math.Max(totalStudents - levelMales, 0);
                double avgPerClass = classes > 0
                    ? Math.Round(totalStudents / (double)classes, 1, MidpointRounding.AwayFromZero)
                    : 0;
                int sharePercent = total > 0
                    ? (int)Math.Round(totalStudents * 100d / total, MidpointRounding.AwayFromZero)
                    : 0;

                return new LevelBreakdown(
                    key,
                    name,
                    classes,
                    totalStudents,
                    levelMales,
                    levelFemales,
                    avgPerClass,
                    sharePercent,
                    BuildAges(g.ToList()));
            })
            .ToList();
    }

    private List<AgeBucket> BuildAges(IReadOnlyList<Student> rows)
    {
        DateOnly today = DateOnly.FromDateTime(_clock.GetLocalNow().DateTime);
        return rows
            .Where(s => s.BirthDate.HasValue)
            .GroupBy(s => StudentAge.AgeAt(s.BirthDate!.Value, today))
            .OrderBy(g => g.Key)
            .Select(g =>
            {
                int males = g.Count(s => IsMale(s.Gender));
                return new AgeBucket(g.Key, males, g.Count() - males);
            })
            .ToList();
    }

    private static bool IsMale(string? gender)
    {
        string value = gender?.Trim() ?? string.Empty;
        return value == "ذكر"
            || value.Equals("M", StringComparison.OrdinalIgnoreCase)
            || value.Equals("male", StringComparison.OrdinalIgnoreCase);
    }

    private static List<RiskCohort> BuildRisks(int total, int dropouts, int notEnrolled, MovementStats movements)
    {
        int denom = Math.Max(total, 1);
        int Width(int value) => Math.Min((int)Math.Round(value * 100d / denom, MidpointRounding.AwayFromZero), 100);
        return
        [
            new(RiskLevel.Critical, "المنقطعون عن الدراسة", "غياب متكرر أو توقف كامل عن التمدرس", dropouts, Width(dropouts)),
            new(RiskLevel.Warning, "غير الملتحقين", "مسجلون لكنهم لم يباشروا الدراسة", notEnrolled, Width(notEnrolled)),
            new(RiskLevel.Monitor, "المغادرون", "انتقلوا إلى مؤسسة أخرى", movements.Departure, Width(movements.Departure)),
            new(RiskLevel.Stable, "الوافدون الجدد", "استقرار في الالتحاق هذا الموسم", movements.Arrival, Width(movements.Arrival)),
        ];
    }

    private List<Milestone> BuildMilestones(string schoolYear, int total = 0, int sections = 0)
    {
        int start = _clock.GetUtcNow().Year;
        string head = schoolYear.Split('/', 2)[0].Trim();
        if (int.TryParse(head, out int parsed) && parsed is > 1900 and < 3000)
        {
            start = parsed;
        }

        return
        [
            new(MilestoneKind.Success, "بداية الموسم الدراسي", $"سبتمبر {start}",
                "انطلاق التسجيلات وتوزيع التلاميذ على الأقسام وفق رغباتهم ومساراتهم.")
            {
                MetricsText = total > 0 ? $"تم تسكين {total} تلميذ في {sections} أقسام" : "تنظيم وتوزيع الأقسام التربوية",
            },
            new(MilestoneKind.Primary, "التقييم النصفي", $"ديسمبر {start}",
                "إنجاز الفروض النصفية وتقييم المستوى العام للتمدرس.")
            {
                MetricsText = "تتبع الفروض المحروسة ومسك النقط الأولية",
            },
            new(MilestoneKind.Danger, "مراجعة التلاميذ المعرضين للخطر", $"فبراير {start + 1}",
                "تحديد التلاميذ الذين يحتاجون لتدخل أو متابعة ميدانية لضمان استمراريتهم الدراسية.")
            {
                MetricsText = "برمجة اجتماعات خلايا اليقظة التربوية والدعم المدرسي",
            },
        ];
    }
}
