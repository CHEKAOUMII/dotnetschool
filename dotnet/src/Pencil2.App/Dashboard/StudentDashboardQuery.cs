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
            catch (Exception ex) when (ex is System.Data.Common.DbException or IOException or InvalidOperationException or TimeoutException)
            {
                Serilog.Log.Warning(ex, "Failed to load subject aliases for dashboard cycle {CycleCode}", cycleCode);
                aliases = null;
            }
        }

        int total = rows.Count;
        int dropouts = rows.Count(s => s.Status == StudentStatus.Dropout);
        int notEnrolled = rows.Count(s => s.Status == StudentStatus.NotEnrolled);

        int sections = rows.Select(s => s.Section?.Trim())
            .Where(s => !string.IsNullOrEmpty(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();
        int active = rows.Count(IsActiveStudent);
        int average = sections > 0 ? (int)Math.Round(total / (double)sections, MidpointRounding.AwayFromZero) : 0;

        int males = rows.Count(s => StudentGender.IsMale(s.Gender));
        int females = rows.Count(s => StudentGender.IsFemale(s.Gender));

        IReadOnlyList<IndexedTimetableActivity> indexedActivities = IndexTimetableActivities(timetableDoc, aliases);
        List<SubjectRatio> ratios = BuildSubjectRatios(rows, indexedActivities);
        List<LevelBreakdown> levelBreakdowns = BuildLevelBreakdowns(
            new LevelBreakdownContext(rows, total, indexedActivities, ageRisk, cycleCode));

        return new DashboardSnapshot(
            new JourneySummary(total, active, sections, levelBreakdowns.Count, average)
            {
                NotEnrolled = notEnrolled,
            },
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

    private sealed record IndexedTimetableActivity(
        string Subject,
        IReadOnlyList<string> Sections,
        string TeacherKey);

    private sealed record LevelBreakdownContext(
        IReadOnlyList<Student> Rows,
        int TotalStudents,
        IReadOnlyList<IndexedTimetableActivity> IndexedActivities,
        AgeRiskCohortSnapshot? AgeRisk,
        string CycleCode);

    private List<LevelBreakdown> BuildLevelBreakdowns(LevelBreakdownContext context)
    {
        return context.Rows
            .Select(student => (
                Student: student,
                Level: ResolveStudentLevel(student, context.AgeRisk, context.CycleCode) ?? student.Level?.Trim()))
            .Where(row => !string.IsNullOrEmpty(row.Level))
            .GroupBy(row => row.Level!, row => row.Student, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key)
            .Select(group => BuildLevelBreakdown(group.Key, group.ToList(), context))
            .ToList();
    }

    private LevelBreakdown BuildLevelBreakdown(
        string key,
        List<Student> levelRows,
        LevelBreakdownContext context)
    {
        string normalizedKey = key.ToUpperInvariant();
        string name = ResolveLevelDisplayName(normalizedKey, key);
        string levelCode = normalizedKey is "1AC" or "2AC" or "3AC"
            && levelRows.Any(student => string.Equals(student.Level?.Trim(), normalizedKey[..1], StringComparison.OrdinalIgnoreCase))
                ? normalizedKey[..1]
                : key;
        int classes = levelRows.Select(s => s.Section?.Trim())
            .Where(s => !string.IsNullOrEmpty(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();
        int totalStudents = levelRows.Count;
        int levelMales = levelRows.Count(s => StudentGender.IsMale(s.Gender));
        int levelFemales = levelRows.Count(s => StudentGender.IsFemale(s.Gender));
        double avgPerClass = classes > 0
            ? Math.Round(totalStudents / (double)classes, 1, MidpointRounding.AwayFromZero)
            : 0;
        int sharePercent = context.TotalStudents > 0
            ? (int)Math.Round(totalStudents * 100d / context.TotalStudents, MidpointRounding.AwayFromZero)
            : 0;

        string? canonical = context.AgeRisk is not null
            ? levelRows
                .Select(student => ResolveStudentLevel(student, context.AgeRisk, context.CycleCode))
                .FirstOrDefault(resolved => resolved is not null)
                ?? EducationLevelStageResolver.Canonicalize(key, context.CycleCode)
            : EducationLevelStageResolver.Canonicalize(key, context.CycleCode);
        LevelAgeSummary? ageSummary = context.AgeRisk?.ByLevel.FirstOrDefault(summary =>
            string.Equals(summary.CanonicalLevelKey, canonical, StringComparison.OrdinalIgnoreCase));
        IReadOnlyList<AgeBucket> ages = context.AgeRisk is null
            ? BuildAges(levelRows)
            : canonical is not null
                && context.AgeRisk.AgeBucketsByLevel.TryGetValue(canonical, out IReadOnlyList<AgeRiskBucket>? riskBuckets)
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
            BuildSubjectRatios(levelRows, context.IndexedActivities),
            canonical,
            ageSummary?.AverageAge,
            ageSummary?.ExpectedAge,
            ageSummary?.RiskCount ?? 0,
            ageSummary?.CriticalCount ?? 0,
            ageSummary?.AtRiskWithinCompulsoryAgeCount ?? 0,
            ageSummary?.InvalidOrMissingBirthDateCount ?? 0,
            ageSummary?.RiskRatePercent ?? 0)
        {
            ActiveStudents = levelRows.Count(IsActiveStudent),
            NotEnrolledStudents = levelRows.Count(s => s.Status == StudentStatus.NotEnrolled),
        };
    }

    private static string? ResolveStudentLevel(
        Student student,
        AgeRiskCohortSnapshot? ageRisk,
        string cycleCode) =>
        ageRisk is null
            ? null
            : EducationLevelStageResolver.ResolveFromSections(
                cycleCode, ageRisk.SectionLevels, student.Section, student.Level);

    private static string ResolveLevelDisplayName(string normalizedKey, string fallbackKey) =>
        StudentDashboardSummaryBuilder.LevelDisplayName(normalizedKey, fallbackKey);

    /// <summary>
    /// Counts only canonical active roster entries as enrolled. Status-evidence cohorts such as
    /// TransferredIn and legacy Inactive rows are not active; an arrival normalizes the student to Active.
    /// </summary>
    private static bool IsActiveStudent(Student student) =>
        student.Status == StudentStatus.Active;

    private static List<IndexedTimetableActivity> IndexTimetableActivities(
        TimetableDocument? doc,
        IReadOnlyCollection<SubjectAlias>? aliases)
    {
        if (doc is null || doc.Activities.Count == 0)
        {
            return [];
        }

        var indexed = new List<IndexedTimetableActivity>(doc.Activities.Count);
        foreach (TimetableActivity activity in doc.Activities)
        {
            string subject = ResolveCanonicalSubjectName(activity.Subject, aliases);
            if (string.IsNullOrWhiteSpace(subject) || ExcludedSubjects.Contains(subject))
            {
                continue;
            }

            List<string> sections = ExtractResolvedSections(activity, doc);
            if (sections.Count == 0)
            {
                continue;
            }

            indexed.Add(new IndexedTimetableActivity(
                subject,
                sections,
                ResolveCanonicalTeacherKey(activity, doc)));
        }

        return indexed;
    }

    private static List<string> ExtractResolvedSections(TimetableActivity activity, TimetableDocument doc)
    {
        var sections = new List<string>();
        if (activity.Classes.Count > 0)
        {
            foreach (string cls in activity.Classes)
            {
                string candidate = doc.ResolveSectionCode(cls) ?? cls.Trim();
                if (!string.IsNullOrEmpty(candidate))
                {
                    sections.Add(candidate);
                }
            }

            return sections;
        }

        if (!string.IsNullOrWhiteSpace(activity.StudentsLabel))
        {
            foreach (StudentGroupReference group in StudentGroupReference.ParseAll(activity.StudentsLabel))
            {
                string candidate = doc.ResolveSectionCode(group.ClassName) ?? group.ClassName.Trim();
                if (!string.IsNullOrEmpty(candidate))
                {
                    sections.Add(candidate);
                }
            }
        }

        return sections;
    }

    private static List<SubjectRatio> BuildSubjectRatios(
        IReadOnlyList<Student> scopeStudents,
        IReadOnlyList<IndexedTimetableActivity> indexedActivities)
    {
        if (indexedActivities.Count == 0 || scopeStudents.Count == 0)
        {
            return [];
        }

        Dictionary<string, (int Total, int Males, int Females)> sectionCounts = CountStudentsBySection(scopeStudents);
        if (sectionCounts.Count == 0)
        {
            return [];
        }

        Dictionary<string, (HashSet<string> Sections, HashSet<string> Teachers)> assignments =
            AggregateSubjectAssignments(indexedActivities, sectionCounts);

        return BuildSubjectRatioList(assignments, sectionCounts, scopeStudents.Count);
    }

    private static Dictionary<string, (int Total, int Males, int Females)> CountStudentsBySection(
        IReadOnlyList<Student> scopeStudents)
    {
        var sectionCounts = new Dictionary<string, (int Total, int Males, int Females)>(StringComparer.OrdinalIgnoreCase);
        foreach (Student student in scopeStudents)
        {
            string? section = student.Section?.Trim();
            if (string.IsNullOrEmpty(section))
            {
                continue;
            }

            sectionCounts.TryGetValue(section, out (int Total, int Males, int Females) current);
            sectionCounts[section] = (
                current.Total + 1,
                current.Males + (StudentGender.IsMale(student.Gender) ? 1 : 0),
                current.Females + (StudentGender.IsFemale(student.Gender) ? 1 : 0));
        }

        return sectionCounts;
    }

    private static Dictionary<string, (HashSet<string> Sections, HashSet<string> Teachers)> AggregateSubjectAssignments(
        IReadOnlyList<IndexedTimetableActivity> indexedActivities,
        Dictionary<string, (int Total, int Males, int Females)> sectionCounts)
    {
        var assignments = new Dictionary<string, (HashSet<string> Sections, HashSet<string> Teachers)>(StringComparer.OrdinalIgnoreCase);
        foreach (IndexedTimetableActivity activity in indexedActivities)
        {
            List<string> matchedSections = [];
            foreach (string section in activity.Sections)
            {
                if (sectionCounts.ContainsKey(section))
                {
                    matchedSections.Add(section);
                }
            }

            if (matchedSections.Count == 0)
            {
                continue;
            }

            if (!assignments.TryGetValue(activity.Subject, out (HashSet<string> Sections, HashSet<string> Teachers) entry))
            {
                entry = (
                    new HashSet<string>(StringComparer.OrdinalIgnoreCase),
                    new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                assignments[activity.Subject] = entry;
            }

            foreach (string section in matchedSections)
            {
                entry.Sections.Add(section);
            }

            if (!string.IsNullOrEmpty(activity.TeacherKey))
            {
                entry.Teachers.Add(activity.TeacherKey);
            }
        }

        return assignments;
    }

    private static List<SubjectRatio> BuildSubjectRatioList(
        Dictionary<string, (HashSet<string> Sections, HashSet<string> Teachers)> assignments,
        Dictionary<string, (int Total, int Males, int Females)> sectionCounts,
        int scopeTotal)
    {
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
                int males = g.Count(s => StudentGender.IsMale(s.Gender));
                int females = g.Count(s => StudentGender.IsFemale(s.Gender));
                return new AgeBucket(g.Key, males, females);
            })
            .ToList();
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
        DateOnly today = DateOnly.FromDateTime(_clock.GetLocalNow().DateTime);
        int start = today.Year;
        string head = schoolYear.Split('/', 2)[0].Trim();
        if (int.TryParse(head, out int parsed) && parsed is > 1900 and < 3000)
        {
            start = parsed;
        }

        var dec1 = new DateOnly(start, 12, 1);
        var feb1 = new DateOnly(start + 1, 2, 1);
        var aug1 = new DateOnly(start + 1, 8, 1);
        MilestoneKind septKind = today >= dec1 ? MilestoneKind.Success : MilestoneKind.Primary;
        MilestoneKind decKind = today >= feb1 ? MilestoneKind.Success : MilestoneKind.Primary;
        MilestoneKind febKind = today >= aug1
            ? MilestoneKind.Success
            : today >= feb1 ? MilestoneKind.Danger : MilestoneKind.Primary;

        return
        [
            new(septKind, "بداية الموسم الدراسي", $"سبتمبر {start}",
                "انطلاق التسجيلات وتوزيع التلاميذ على الأقسام وفق رغباتهم ومساراتهم.")
            {
                MetricsText = total > 0 ? $"تم تسكين {total} تلميذ في {sections} أقسام" : "تنظيم وتوزيع الأقسام التربوية",
            },
            new(decKind, "التقييم النصفي", $"ديسمبر {start}",
                "إنجاز الفروض النصفية وتقييم المستوى العام للتمدرس.")
            {
                MetricsText = "تتبع الفروض المحروسة ومسك النقط الأولية",
            },
            new(febKind, "مراجعة التلاميذ المعرضين للخطر", $"فبراير {start + 1}",
                "تحديد التلاميذ الذين يحتاجون لتدخل أو متابعة ميدانية لضمان استمراريتهم الدراسية.")
            {
                MetricsText = "برمجة اجتماعات خلايا اليقظة التربوية والدعم المدرسي",
            },
        ];
    }
}
