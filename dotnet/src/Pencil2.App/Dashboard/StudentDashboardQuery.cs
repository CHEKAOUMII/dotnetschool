// Real adapter for the home page: age/gender distribution, summary, subject
// student/teacher ratios, and risk cohorts come from the students and timetable stores.
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.Fet;
using Pencil2.Application.Students;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Domain.Teachers;

namespace Pencil2.App.Dashboard;

public sealed class StudentDashboardQuery : IDashboardQuery
{
    private static readonly HashSet<string> ExcludedSubjects = new(StringComparer.OrdinalIgnoreCase)
    {
        "الاقتصاد العام والإحصاء",
        "القانون",
        "المحاسبة والرياضيات المالية",
        "معلوميات التدبير",
        "المواكبة",
        "الاقتصاد والتنظيم الإداري للمقاولات",
        "المواظبة والسلوك",
    };

    private readonly IStudentRepository _students;
    private readonly ITimetableDataStore? _timetableStore;
    private readonly ISubjectAliasStore? _subjectAliases;
    private readonly TimeProvider _clock;
    private readonly IStudentAgeRiskQueryService? _ageRisk;

    public StudentDashboardQuery(
        IStudentRepository students,
        TimeProvider? clock = null,
        ITimetableDataStore? timetableStore = null,
        ISubjectAliasStore? subjectAliases = null,
        IStudentAgeRiskQueryService? ageRisk = null)
    {
        ArgumentNullException.ThrowIfNull(students);
        _students = students;
        _clock = clock ?? TimeProvider.System;
        _timetableStore = timetableStore;
        _subjectAliases = subjectAliases;
        _ageRisk = ageRisk;
    }

    public async Task<DashboardSnapshot> GetSnapshotAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        IReadOnlyList<Student> rows = await _students.ListByYearAsync(schoolYear, cycleCode, ct).ConfigureAwait(false);
        MovementStats movements = await _students.GetMovementStatsAsync(schoolYear, cycleCode, ct).ConfigureAwait(false);
        AgeRiskCohortSnapshot? ageRisk = _ageRisk is null
            ? null
            : await _ageRisk.BuildAsync(schoolYear, cycleCode, ct).ConfigureAwait(false);

        TimetableDocument? timetableDoc = null;
        IReadOnlyCollection<SubjectAlias>? aliases = null;
        if (_timetableStore is not null)
        {
            TimetableDataRow? timetableRow = await _timetableStore.GetAsync(schoolYear, cycleCode, ct).ConfigureAwait(false);
            if (timetableRow is not null
                && !string.IsNullOrWhiteSpace(timetableRow.DataJson)
                && TimetableDocumentCodec.TryDecode(timetableRow.DataJson, out TimetableDocument? decoded, out _))
            {
                timetableDoc = decoded;
            }
        }

        if (timetableDoc is not null && _subjectAliases is not null)
        {
            try
            {
                aliases = await _subjectAliases.ListByCycleAsync(cycleCode, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Serilog.Log.Warning(ex, "Failed to load subject aliases for dashboard cycle {CycleCode}", cycleCode);
                aliases = null;
            }
        }

        int total = rows.Count;
        int dropouts = rows.Count(s => s.Status == StudentStatus.Dropout);
        int notEnrolled = rows.Count(s => s.Status == StudentStatus.NotEnrolled);

        int sections = rows.Select(s => s.Section?.Trim()).Where(s => !string.IsNullOrEmpty(s)).Distinct().Count();
        int active = rows.Count(s => s.Status == StudentStatus.Active);
        int average = sections > 0 ? (int)Math.Round(total / (double)sections, MidpointRounding.AwayFromZero) : 0;

        int males = rows.Count(s => IsMale(s.Gender));
        int females = Math.Max(total - males, 0);

        List<SubjectRatio> ratios = BuildSubjectRatios(rows, timetableDoc, aliases);
        List<LevelBreakdown> levelBreakdowns =
            BuildLevelBreakdowns(rows, total, timetableDoc, aliases, ageRisk, cycleCode);

        return new DashboardSnapshot(
            new JourneySummary(total, active, sections, levelBreakdowns.Count, average),
            ageRisk is null ? BuildAges(rows) : ToAgeBuckets(ageRisk.AllLevelsAgeBuckets),
            ratios,
            BuildRisks(total, dropouts, notEnrolled, movements, ageRisk),
            BuildMilestones(schoolYear, total, sections))
        {
            Males = males,
            Females = females,
            LevelBreakdowns = levelBreakdowns,
            AgeRiskCohort = ageRisk,
        };
    }

    private List<LevelBreakdown> BuildLevelBreakdowns(
        IReadOnlyList<Student> rows,
        int total,
        TimetableDocument? timetableDoc,
        IReadOnlyCollection<SubjectAlias>? aliases,
        AgeRiskCohortSnapshot? ageRisk,
        string cycleCode)
    {
        string? ResolveLevel(Student student) => ageRisk is null
            ? null
            : EducationLevelStageResolver.ResolveFromSections(
                cycleCode, ageRisk.SectionLevels, student.Section, student.Level);

        return rows.Select(student => (
                Student: student,
                Level: ResolveLevel(student) ?? student.Level?.Trim()))
            .Where(row => !string.IsNullOrEmpty(row.Level))
            .GroupBy(row => row.Level!, row => row.Student, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key)
            .Select(g =>
            {
                string key = g.Key;
                string name = key switch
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
                    "TC" or "tc" => "الجذع المشترك",
                    "1BAC" or "1bac" => "الأولى بكالوريا",
                    "2BAC" or "2bac" => "الثانية بكالوريا",
                    _ => "المستوى " + key,
                };

                List<Student> levelRows = g.ToList();
                string levelCode = key is "1AC" or "2AC" or "3AC"
                    && levelRows.Any(student => student.Level?.Trim() == key[..1])
                        ? key[..1]
                        : key;
                int classes = levelRows.Select(s => s.Section?.Trim()).Where(s => !string.IsNullOrEmpty(s)).Distinct().Count();
                int totalStudents = levelRows.Count;
                int levelMales = levelRows.Count(s => IsMale(s.Gender));
                int levelFemales = Math.Max(totalStudents - levelMales, 0);
                double avgPerClass = classes > 0
                    ? Math.Round(totalStudents / (double)classes, 1, MidpointRounding.AwayFromZero)
                    : 0;
                int sharePercent = total > 0
                    ? (int)Math.Round(totalStudents * 100d / total, MidpointRounding.AwayFromZero)
                    : 0;

                string? canonical = ageRisk is not null
                    ? ResolveLevel(levelRows[0])
                    : EducationLevelStageResolver.Canonicalize(key, cycleCode);
                LevelAgeSummary? ageSummary = ageRisk?.ByLevel.FirstOrDefault(summary =>
                    string.Equals(summary.CanonicalLevelKey, canonical, StringComparison.OrdinalIgnoreCase));
                IReadOnlyList<AgeBucket> ages = ageRisk is null
                    ? BuildAges(levelRows)
                    : canonical is not null
                        && ageRisk.AgeBucketsByLevel.TryGetValue(canonical, out IReadOnlyList<AgeRiskBucket>? riskBuckets)
                            ? ToAgeBuckets(riskBuckets)
                            : [];

                return new LevelBreakdown(
                    levelCode,
                    name,
                    classes,
                    totalStudents,
                    levelMales,
                    levelFemales,
                    avgPerClass,
                    sharePercent,
                    ages,
                    BuildSubjectRatios(levelRows, timetableDoc, aliases),
                    canonical,
                    ageSummary?.AverageAge,
                    ageSummary?.ExpectedAge,
                    ageSummary?.RiskCount ?? 0,
                    ageSummary?.CriticalCount ?? 0,
                    ageSummary?.AtRiskWithinCompulsoryAgeCount ?? 0,
                    ageSummary?.InvalidOrMissingBirthDateCount ?? 0,
                    ageSummary?.RiskRatePercent ?? 0)
                {
                    ActiveStudents = levelRows.Count(s => s.Status == StudentStatus.Active),
                    NotEnrolledStudents = levelRows.Count(s => s.Status == StudentStatus.NotEnrolled),
                };
            })
            .ToList();
    }

    private static List<SubjectRatio> BuildSubjectRatios(
        IReadOnlyList<Student> scopeStudents,
        TimetableDocument? doc,
        IReadOnlyCollection<SubjectAlias>? aliases)
    {
        if (doc is null || doc.Activities.Count == 0 || scopeStudents.Count == 0)
        {
            return [];
        }

        var sectionCounts = new Dictionary<string, (int Total, int Males, int Females)>(StringComparer.OrdinalIgnoreCase);
        foreach (Student student in scopeStudents)
        {
            string? section = student.Section?.Trim();
            if (string.IsNullOrEmpty(section))
            {
                continue;
            }

            sectionCounts.TryGetValue(section, out (int Total, int Males, int Females) current);
            bool isMale = IsMale(student.Gender);
            sectionCounts[section] = (
                current.Total + 1,
                current.Males + (isMale ? 1 : 0),
                current.Females + (isMale ? 0 : 1));
        }

        if (sectionCounts.Count == 0)
        {
            return [];
        }

        var assignments = new Dictionary<string, (HashSet<string> Sections, HashSet<string> Teachers)>(StringComparer.OrdinalIgnoreCase);

        foreach (TimetableActivity activity in doc.Activities)
        {
            string subject = ResolveCanonicalSubjectName(activity.Subject, aliases);
            if (string.IsNullOrWhiteSpace(subject) || ExcludedSubjects.Contains(subject))
            {
                continue;
            }

            List<string> matchedSections = [];
            if (activity.Classes.Count > 0)
            {
                foreach (string cls in activity.Classes)
                {
                    string candidate = doc.ResolveSectionCode(cls) ?? cls.Trim();
                    if (!string.IsNullOrEmpty(candidate) && sectionCounts.ContainsKey(candidate))
                    {
                        matchedSections.Add(candidate);
                    }
                }
            }
            else if (!string.IsNullOrWhiteSpace(activity.StudentsLabel))
            {
                foreach (StudentGroupReference group in StudentGroupReference.ParseAll(activity.StudentsLabel))
                {
                    string candidate = doc.ResolveSectionCode(group.ClassName) ?? group.ClassName.Trim();
                    if (!string.IsNullOrEmpty(candidate) && sectionCounts.ContainsKey(candidate))
                    {
                        matchedSections.Add(candidate);
                    }
                }
            }

            if (matchedSections.Count == 0)
            {
                continue;
            }

            if (!assignments.TryGetValue(subject, out (HashSet<string> Sections, HashSet<string> Teachers) entry))
            {
                entry = (
                    new HashSet<string>(StringComparer.OrdinalIgnoreCase),
                    new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                assignments[subject] = entry;
            }

            foreach (string section in matchedSections)
            {
                entry.Sections.Add(section);
            }

            string teacherKey = ResolveCanonicalTeacherKey(activity, doc);
            if (!string.IsNullOrEmpty(teacherKey))
            {
                entry.Teachers.Add(teacherKey);
            }
        }

        int scopeTotal = scopeStudents.Count;
        var results = new List<SubjectRatio>(assignments.Count);

        foreach ((string subject, (HashSet<string> sections, HashSet<string> teachers)) in assignments)
        {
            int teacherCount = teachers.Count;
            if (teacherCount == 0 || sections.Count == 0)
            {
                continue;
            }

            int totalStudents = 0;
            int maleStudents = 0;
            int femaleStudents = 0;
            foreach (string sec in sections)
            {
                if (sectionCounts.TryGetValue(sec, out (int Total, int Males, int Females) counts))
                {
                    totalStudents += counts.Total;
                    maleStudents += counts.Males;
                    femaleStudents += counts.Females;
                }
            }

            if (totalStudents == 0)
            {
                continue;
            }

            int ratio = (int)Math.Round(totalStudents / (double)teacherCount, MidpointRounding.AwayFromZero);
            int femaleRatio = (int)Math.Round(femaleStudents / (double)teacherCount, MidpointRounding.AwayFromZero);
            int sharePercent = scopeTotal > 0
                ? Math.Min((int)Math.Round(totalStudents * 100d / scopeTotal, MidpointRounding.AwayFromZero), 100)
                : 0;

            results.Add(new SubjectRatio(
                subject,
                ratio,
                femaleRatio,
                teacherCount,
                totalStudents,
                maleStudents,
                femaleStudents,
                sections.Count,
                sharePercent));
        }

        return results
            .OrderByDescending(r => r.StudentCount)
            .ThenByDescending(r => r.Ratio)
            .ThenBy(r => r.Subject, StringComparer.Ordinal)
            .ToList();
    }

    private static string ResolveCanonicalSubjectName(
        SubjectIdentity subject,
        IReadOnlyCollection<SubjectAlias>? aliases)
    {
        if (!string.IsNullOrWhiteSpace(subject.SubjectCode)
            && SubjectCatalog.CodeToLabel.TryGetValue(subject.SubjectCode.Trim(), out string? directLabel))
        {
            return directLabel;
        }

        string raw = !string.IsNullOrWhiteSpace(subject.SubjectName)
            ? subject.SubjectName.Trim()
            : subject.SourceName?.Trim() ?? string.Empty;
        if (raw.Length == 0)
        {
            return string.Empty;
        }

        FetSubjectResolution res = FetSubjectResolver.Resolve(raw, aliases);
        string? code = res.SubjectCode ?? res.SuggestedCode;
        if (!string.IsNullOrWhiteSpace(code)
            && SubjectCatalog.CodeToLabel.TryGetValue(code.Trim(), out string? resolvedLabel))
        {
            return resolvedLabel;
        }

        return raw;
    }

    private static string ResolveCanonicalTeacherKey(TimetableActivity activity, TimetableDocument doc)
    {
        TeacherIdentity? teacher = activity.Teacher ?? doc.ResolveTeacher(activity.TeacherKey);
        if (teacher?.TeacherId is > 0 and int id)
        {
            return $"id:{id}";
        }

        string? name = teacher?.TeacherName ?? teacher?.DisplayName;
        if (!string.IsNullOrWhiteSpace(name))
        {
            return $"name:{name.Trim().ToLowerInvariant()}";
        }

        return activity.TeacherKey?.Trim() ?? string.Empty;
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

    private static List<RiskCohort> BuildRisks(
        int total,
        int dropouts,
        int notEnrolled,
        MovementStats movements,
        AgeRiskCohortSnapshot? ageRisk)
    {
        int denom = Math.Max(total, 1);
        int Width(int value) => Math.Min((int)Math.Round(value * 100d / denom, MidpointRounding.AwayFromZero), 100);
        var risks = new List<RiskCohort>
        {
            new(RiskLevel.Critical, "المنقطعون عن الدراسة", "غياب متكرر أو توقف كامل عن التمدرس", dropouts, Width(dropouts)),
            new(RiskLevel.Warning, "غير الملتحقين", "مسجلون لكنهم لم يباشروا الدراسة", notEnrolled, Width(notEnrolled)),
            new(RiskLevel.Monitor, "المغادرون", "انتقلوا إلى مؤسسة أخرى", movements.Departure, Width(movements.Departure)),
            new(RiskLevel.Stable, "الوافدون الجدد", "استقرار في الالتحاق هذا الموسم", movements.Arrival, Width(movements.Arrival)),
        };
        if (ageRisk is not null)
        {
            int within = ageRisk.AtRiskStudents.Count(item =>
                item.Evaluation.CompulsoryStatus == CompulsorySchoolingStatus.WithinCompulsoryAge);
            string cutoffLabel = ageRisk.Policy.CompulsorySchoolingMaxAge
                == LevelAgePolicy.DefaultCompulsorySchoolingMaxAge
                    ? "ضمن السن الإلزامي"
                    : "ضمن الحد المبلّغ المضبوط";
            risks.Insert(0, new(
                RiskLevel.Critical,
                "المتجاوزون للسن / الأكثر تكراراً",
                $"{within} منهم {cutoffLabel}",
                ageRisk.AtRiskStudents.Count,
                Width(ageRisk.AtRiskStudents.Count))
            {
                IsAgeRisk = true,
                WithinCompulsoryAgeCount = within,
            });
        }

        return risks;
    }

    private static List<AgeBucket> ToAgeBuckets(IReadOnlyList<AgeRiskBucket> buckets) =>
        buckets.Select(bucket => new AgeBucket(
            bucket.Age, bucket.Males, bucket.Females, bucket.RiskCount, bucket.CriticalCount)).ToList();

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
