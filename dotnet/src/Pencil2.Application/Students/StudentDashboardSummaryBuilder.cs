using Pencil2.Domain.Students;

namespace Pencil2.Application.Students;

/// <summary>Only the roster fields needed for dashboard statistics and subject ratios.</summary>
public sealed record StudentDashboardRow(
    string? Section, string Level, StudentStatus Status, string? Gender, DateOnly? BirthDate)
{
    public static StudentDashboardRow FromStudent(Student student) =>
        new(student.Section, student.Level, student.Status, student.Gender, student.BirthDate);
}

/// <summary>
/// Roster summary shared by the server read slice. Counting matches
/// <c>StudentDashboardQuery</c> for the home-page summary when no timetable or age-risk cohort is applied:
/// only <see cref="StudentStatus.Active"/> is enrolled, and gender uses <see cref="StudentGender"/>.
/// </summary>
public static class StudentDashboardSummaryBuilder
{
    public static StudentDashboardSummary Build(
        string cycleCode,
        string schoolYear,
        IReadOnlyList<Student> rows,
        MovementStats movements,
        DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(rows);
        return BuildFromRows(cycleCode, schoolYear, rows.Select(StudentDashboardRow.FromStudent).ToArray(), movements, today);
    }

    public static StudentDashboardSummary BuildFromRows(
        string cycleCode,
        string schoolYear,
        IReadOnlyList<StudentDashboardRow> rows,
        MovementStats movements,
        DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(movements);
        ArgumentException.ThrowIfNullOrWhiteSpace(cycleCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);

        int total = rows.Count;
        int dropouts = rows.Count(student => student.Status == StudentStatus.Dropout);
        int notEnrolled = rows.Count(student => student.Status == StudentStatus.NotEnrolled);
        int sections = rows.Select(student => student.Section?.Trim())
            .Where(section => !string.IsNullOrEmpty(section))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();
        int active = rows.Count(student => student.Status == StudentStatus.Active);
        int average = sections > 0 ? (int)Math.Round(total / (double)sections, MidpointRounding.AwayFromZero) : 0;
        int males = rows.Count(student => StudentGender.IsMale(student.Gender));
        int females = rows.Count(student => StudentGender.IsFemale(student.Gender));

        List<StudentDashboardLevelSummary> levels = rows
            .Select(student => student.Level?.Trim())
            .Where(level => !string.IsNullOrEmpty(level))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(level => level, StringComparer.OrdinalIgnoreCase)
            .Select(level => BuildLevel(level!, rows, total))
            .ToList();

        List<StudentDashboardAgeSummary> ages = rows
            .Where(student => student.BirthDate.HasValue)
            .GroupBy(student => StudentAge.AgeAt(student.BirthDate!.Value, today))
            .OrderBy(group => group.Key)
            .Select(group => new StudentDashboardAgeSummary(
                group.Key,
                group.Count(StudentGenderIsMale),
                group.Count(StudentGenderIsFemale)))
            .ToList();

        return new StudentDashboardSummary(
            cycleCode.Trim(),
            schoolYear.Trim(),
            total,
            active,
            sections,
            levels.Count,
            average,
            notEnrolled,
            dropouts,
            males,
            females,
            movements.Arrival,
            movements.Departure,
            levels,
            ages,
            BuildRisks(total, dropouts, notEnrolled, movements),
            BuildMilestones(schoolYear, today, total, sections));
    }

    public static string LevelDisplayName(string normalizedKey, string fallbackKey) => normalizedKey switch
    {
        "1" or "1AC" => "الأولى ثانوي إعدادي",
        "2" or "2AC" => "الثانية ثانوي إعدادي",
        "3" or "3AC" => "الثالثة ثانوي إعدادي",
        "1AP" => "الأولى ابتدائي",
        "2AP" => "الثانية ابتدائي",
        "3AP" => "الثالثة ابتدائي",
        "4AP" => "الرابعة ابتدائي",
        "5AP" => "الخامسة ابتدائي",
        "6AP" => "السادسة ابتدائي",
        "TC" => "الجذع المشترك",
        "1BAC" => "الأولى بكالوريا",
        "2BAC" => "الثانية بكالوريا",
        _ => "المستوى " + fallbackKey,
    };

    private static bool StudentGenderIsMale(StudentDashboardRow student) => StudentGender.IsMale(student.Gender);

    private static bool StudentGenderIsFemale(StudentDashboardRow student) => StudentGender.IsFemale(student.Gender);

    private static StudentDashboardLevelSummary BuildLevel(string key, IReadOnlyList<StudentDashboardRow> rows, int totalStudents)
    {
        List<StudentDashboardRow> levelRows = rows
            .Where(student => string.Equals(student.Level?.Trim(), key, StringComparison.OrdinalIgnoreCase))
            .ToList();
        string normalizedKey = key.ToUpperInvariant();
        string levelCode = normalizedKey is "1AC" or "2AC" or "3AC"
            && levelRows.Any(student => string.Equals(student.Level?.Trim(), normalizedKey[..1], StringComparison.OrdinalIgnoreCase))
                ? normalizedKey[..1]
                : key;
        int classes = levelRows.Select(student => student.Section?.Trim())
            .Where(section => !string.IsNullOrEmpty(section))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();
        int students = levelRows.Count;
        double avgPerClass = classes > 0
            ? Math.Round(students / (double)classes, 1, MidpointRounding.AwayFromZero)
            : 0;
        int sharePercent = totalStudents > 0
            ? (int)Math.Round(students * 100d / totalStudents, MidpointRounding.AwayFromZero)
            : 0;
        return new StudentDashboardLevelSummary(
            levelCode,
            LevelDisplayName(normalizedKey, key),
            classes,
            students,
            levelRows.Count(StudentGenderIsMale),
            levelRows.Count(StudentGenderIsFemale),
            avgPerClass,
            sharePercent,
            levelRows.Count(student => student.Status == StudentStatus.Active),
            levelRows.Count(student => student.Status == StudentStatus.NotEnrolled));
    }

    private static IReadOnlyList<StudentDashboardRiskSummary> BuildRisks(
        int total,
        int dropouts,
        int notEnrolled,
        MovementStats movements)
    {
        int denom = Math.Max(total, 1);
        int Width(int value) => Math.Min((int)Math.Round(value * 100d / denom, MidpointRounding.AwayFromZero), 100);
        return
        [
            new("Critical", "المنقطعون عن الدراسة", "غياب متكرر أو توقف كامل عن التمدرس", dropouts, Width(dropouts)),
            new("Warning", "غير الملتحقين", "مسجلون لكنهم لم يباشروا الدراسة", notEnrolled, Width(notEnrolled)),
            new("Monitor", "المغادرون", "انتقلوا إلى مؤسسة أخرى", movements.Departure, Width(movements.Departure)),
            new("Stable", "الوافدون الجدد", "استقرار في الالتحاق هذا الموسم", movements.Arrival, Width(movements.Arrival)),
        ];
    }

    private static IReadOnlyList<StudentDashboardMilestoneSummary> BuildMilestones(
        string schoolYear,
        DateOnly today,
        int total,
        int sections)
    {
        int start = today.Year;
        string head = schoolYear.Split('/', 2)[0].Trim();
        if (int.TryParse(head, out int parsed) && parsed is > 1900 and < 3000)
        {
            start = parsed;
        }

        var dec1 = new DateOnly(start, 12, 1);
        var feb1 = new DateOnly(start + 1, 2, 1);
        var aug1 = new DateOnly(start + 1, 8, 1);
        string septKind = today >= dec1 ? "Success" : "Primary";
        string decKind = today >= feb1 ? "Success" : "Primary";
        string febKind = today >= aug1 ? "Success" : today >= feb1 ? "Danger" : "Primary";
        return
        [
            new(septKind, "بداية الموسم الدراسي", $"سبتمبر {start}",
                "انطلاق التسجيلات وتوزيع التلاميذ على الأقسام وفق رغباتهم ومساراتهم.",
                total > 0 ? $"تم تسكين {total} تلميذ في {sections} أقسام" : "تنظيم وتوزيع الأقسام التربوية"),
            new(decKind, "التقييم النصفي", $"ديسمبر {start}",
                "إنجاز الفروض النصفية وتقييم المستوى العام للتمدرس.",
                "تتبع الفروض المحروسة ومسك النقط الأولية"),
            new(febKind, "مراجعة التلاميذ المعرضين للخطر", $"فبراير {start + 1}",
                "تحديد التلاميذ الذين يحتاجون لتدخل أو متابعة ميدانية لضمان استمراريتهم الدراسية.",
                "برمجة اجتماعات خلايا اليقظة التربوية والدعم المدرسي"),
        ];
    }
}

public sealed record StudentDashboardSummary(
    string CycleCode,
    string SchoolYear,
    int Total,
    int Active,
    int Sections,
    int Levels,
    int AveragePerSection,
    int NotEnrolled,
    int Dropouts,
    int Males,
    int Females,
    int Arrivals,
    int Departures,
    IReadOnlyList<StudentDashboardLevelSummary> LevelBreakdowns,
    IReadOnlyList<StudentDashboardAgeSummary> Ages,
    IReadOnlyList<StudentDashboardRiskSummary> Risks,
    IReadOnlyList<StudentDashboardMilestoneSummary> Milestones);

public sealed record StudentDashboardLevelSummary(
    string LevelCode,
    string Name,
    int Classes,
    int TotalStudents,
    int Males,
    int Females,
    double AvgPerClass,
    int SharePercent,
    int ActiveStudents,
    int NotEnrolledStudents);

public sealed record StudentDashboardAgeSummary(int Age, int Males, int Females);

public sealed record StudentDashboardRiskSummary(
    string Level,
    string Label,
    string Note,
    int Value,
    int WidthPercent);

public sealed record StudentDashboardMilestoneSummary(
    string Kind,
    string Title,
    string Date,
    string Text,
    string MetricsText);
