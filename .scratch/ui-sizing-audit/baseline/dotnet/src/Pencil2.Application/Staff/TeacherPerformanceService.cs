// Pencil2 — §5.7 متابعة الأداء (tracking-teachers-performance): the analysis service
// behind the performance page. Pure port of js/pages/tracking-teachers-performance.js
// (1774 L): buildTeacherRows (equal-weight average, pass rate, semester diff),
// getTeacherRating, rank + benchmark (renderKpis / renderTeacherCard), the exam-trend
// classifier (renderTeacherTrendChart), gradeBands distribution, section bars,
// semester comparison, radar scores, the compensation & support block
// (renderCompSupportCharts) and the inspections & activities block
// (renderTeacherActivities). Every formula cites its legacy function.
//
// Known legacy quirks kept on purpose (§6 governing principle):
// - PQ-P1: the unused renderKpisBySubject "weighted" KPI block is NOT ported.
// - Q9/PQ-P2: teachers/tags/compensation are NOT cycle-filtered — only grades are
//   (grades:getAll is cycle-scoped via resolveCycleForRequest); name matching
//   mitigates.
// - D-SF7: gradeBands previously left [9.99,10), [11.99,12), [13.99,14), [15.99,16) un-binned;
//   BuildDistribution now classifies via GradeBands.Classify so every grade is counted once.
// - the trend tie-break uses the grade row Id (insertion order) because the rebuilt
//   grades table carries no created_at column (legacy orders by created_at).
using System.Globalization;
using System.Text;
using Pencil2.Application.Auth;
using Pencil2.Application.Common;
using Pencil2.Application.Grades;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Teachers;

namespace Pencil2.Application.Staff;

public sealed class TeacherPerformanceService : ITeacherPerformanceService
{
    private readonly IGradeStore _grades;
    private readonly ICompensationRepository _compensation;
    private readonly ISupportSessionReader _support;
    private readonly ITagNoteRepository _tags;
    private readonly IActorProvider _actor;
    private readonly ISchoolYearProvider _schoolYears;
    private readonly TimeProvider _clock;

    public TeacherPerformanceService(
        IGradeStore grades,
        ICompensationRepository compensation,
        ISupportSessionReader support,
        ITagNoteRepository tags,
        IActorProvider actor,
        ISchoolYearProvider schoolYears,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(grades);
        ArgumentNullException.ThrowIfNull(compensation);
        ArgumentNullException.ThrowIfNull(support);
        ArgumentNullException.ThrowIfNull(tags);
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(schoolYears);
        _grades = grades;
        _compensation = compensation;
        _support = support;
        _tags = tags;
        _actor = actor;
        _schoolYears = schoolYears;
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>Tag keys that count as inspection visits (everything else = activity).</summary>
    private const string InspectionTagKey = "inspection";

    private const string UnspecifiedSection = "غير محدد";

    /// <summary>Section bars show at most 10 sections (legacy renderTeacherSectionChart slice).</summary>
    private const int MaxSectionBars = 10;

    /// <summary>Semester comparison shows at most 15 teachers without a selection.</summary>
    private const int MaxSemesterCompare = 15;

    /// <summary>Support-section bars show at most 6 sections (legacy _buildSupportCard).</summary>
    private const int MaxSupportBars = 6;

    private readonly object _cacheLock = new();
    private (string Year, string Cycle, IReadOnlyList<GradeRecord> Rows, List<GradeContext> Contexts)? _cachedData;

    [ReadOnlyOperation("Clears in-memory grade context memoization cache")]
    public void InvalidateCache()
    {
        lock (_cacheLock)
        {
            _cachedData = null;
        }
    }

    private async Task<(IReadOnlyList<GradeRecord> Rows, List<GradeContext> Contexts)> GetGradeDataAsync(
        string year, string cycle, CancellationToken ct)
    {
        lock (_cacheLock)
        {
            if (_cachedData is { } cached
                && string.Equals(cached.Year, year, StringComparison.Ordinal)
                && string.Equals(cached.Cycle, cycle, StringComparison.Ordinal))
            {
                return (cached.Rows, cached.Contexts);
            }
        }

        IReadOnlyList<GradeRecord> rows = await _grades.ListByYearAsync(year, cycle, ct).ConfigureAwait(false);
        List<GradeContext> contexts = ToContexts(rows);

        lock (_cacheLock)
        {
            _cachedData = (year, cycle, rows, contexts);
            return (rows, contexts);
        }
    }

    public async Task<IReadOnlyList<string>> GetSubjectOptionsAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        (string year, string cycle) = await ResolveScopeAsync(schoolYear, cycleCode, ct).ConfigureAwait(false);
        (IReadOnlyList<GradeRecord> rows, _) = await GetGradeDataAsync(year, cycle, ct).ConfigureAwait(false);
        return BuildSubjectOptions(rows);
    }

    /// <summary>
    /// ADDITIVE contract member (not in the original contract — noted in the parity
    /// report): the legacy cascade is subject → semester → teacher, and the semester
    /// dropdown is derived from the subject-filtered grades (renderSemesterFilter).
    /// </summary>
    public async Task<IReadOnlyList<string>> GetSemesterOptionsAsync(
        string schoolYear, string cycleCode, string? subject, CancellationToken ct = default)
    {
        (string year, string cycle) = await ResolveScopeAsync(schoolYear, cycleCode, ct).ConfigureAwait(false);
        (_, List<GradeContext> contexts) = await GetGradeDataAsync(year, cycle, ct).ConfigureAwait(false);
        IEnumerable<double> semesters = contexts
            .Where(g => subject is null || subject.Length == 0 || string.Equals(g.Subject, subject, StringComparison.Ordinal))
            .Select(g => g.SemesterNumber)
            .Where(n => n is not null and > 0)
            .Select(n => n!.Value)
            .Distinct();
        return semesters
            .OrderBy(n => n)
            .Select(FormatSemester)
            .ToList();
    }

    /// <summary>Cascade step 3: teachers from the subject+semester-filtered grades,
    /// keyed id:/name:, first occurrence wins, sorted by Arabic display name
    /// (legacy renderTeacherFilter).</summary>
    public async Task<IReadOnlyList<PerformanceTeacherOption>> GetTeacherOptionsAsync(
        PerformanceInputs inputs, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        (string year, string cycle) = await ResolveScopeAsync(inputs.SchoolYear, inputs.CycleCode, ct).ConfigureAwait(false);
        (_, List<GradeContext> contexts) = await GetGradeDataAsync(year, cycle, ct).ConfigureAwait(false);
        List<GradeContext> baseFiltered = ApplyBaseFilter(contexts, inputs.Subject, inputs.Semester);

        Dictionary<string, string> teacherMap = new(StringComparer.Ordinal);
        foreach (GradeContext grade in baseFiltered)
        {
            if (grade.Teacher.Length > 0 && grade.TeacherKey.Length > 0 && !teacherMap.ContainsKey(grade.TeacherKey))
            {
                teacherMap[grade.TeacherKey] = grade.Teacher;
            }
        }

        return teacherMap
            .OrderBy(pair => pair.Value, ArabicComparer)
            .Select(pair => new PerformanceTeacherOption(pair.Key, pair.Value))
            .ToList();
    }

    [ReadOnlyOperation]
    public async Task<PerformanceAnalysis> AnalyzeAsync(PerformanceInputs inputs, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        (string year, string cycle) = await ResolveScopeAsync(inputs.SchoolYear, inputs.CycleCode, ct).ConfigureAwait(false);
        (_, List<GradeContext> contexts) = await GetGradeDataAsync(year, cycle, ct).ConfigureAwait(false);
        List<GradeContext> baseFiltered = ApplyBaseFilter(contexts, inputs.Subject, inputs.Semester);

        // runAnalysis: rows sorted pass rate desc, avg desc, grade count desc.
        List<TeacherRow> analysisRows = BuildTeacherRows(baseFiltered)
            .OrderByDescending(r => r.PassRate)
            .ThenByDescending(r => r.Average)
            .ThenByDescending(r => r.GradeCount)
            .ToList();

        // The selected teacher always falls back to the first row (renderTeacherCard).
        string selectedKey = inputs.TeacherKey is { Length: > 0 } key && analysisRows.Any(r => r.TeacherKey == key)
            ? key
            : analysisRows.Count > 0 ? analysisRows[0].TeacherKey : string.Empty;
        TeacherRow? selected = analysisRows.FirstOrDefault(r => r.TeacherKey == selectedKey);
        List<GradeContext> teacherGrades = selected is null
            ? []
            : baseFiltered.Where(g => g.TeacherKey == selectedKey).ToList();

        List<string> warnings = [];
        if (baseFiltered.Count == 0)
        {
            // renderStateLine empty state.
            warnings.Add("لا توجد معطيات تطابق الفلاتر الحالية.");
        }

        int invalidTeacherRows = contexts.Count(g => g.TeacherKey.Length == 0);
        if (invalidTeacherRows > 0)
        {
            // renderStateLine: «… N سجل يحتاج تصحيح.» (grades without a usable teacher).
            warnings.Add($"{invalidTeacherRows} سجل يحتاج تصحيح.");
        }

        return new PerformanceAnalysis(
            Rows: analysisRows.Select(r => ToContractRow(r, analysisRows)).ToList(),
            SectionBars: BuildSectionBars(teacherGrades),
            Distribution: BuildDistribution(teacherGrades.Select(g => g.Grade)),
            SemesterCompare: BuildSemesterCompare(analysisRows, selected),
            Radar: selected is null ? null : BuildRadar(selected),
            CompSupport: await BuildCompSupportAsync(selected?.Teacher, year, ct).ConfigureAwait(false),
            Activities: await BuildActivitiesAsync(selected, year, ct).ConfigureAwait(false),
            Warnings: warnings);
    }

    /// <summary>Legacy exportReport: BOM, verbatim Arabic header row, sorted pass rate
    /// desc then avg desc, filename tracking-teachers-performance-YYYY-MM-DD.csv (UTC day
    /// of the injected clock). Numeric cells are emitted raw like the legacy page —
    /// CsvExporter.EscapeCell would formula-harden "+1.50" diffs, which the legacy
    /// export never does.</summary>
    [ReadOnlyOperation]
    public async Task<(string FileName, string Content)> ExportCsvAsync(
        PerformanceInputs inputs, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        PerformanceAnalysis analysis = await AnalyzeAsync(inputs, ct).ConfigureAwait(false);
        List<TeacherPerformanceRow> sorted = analysis.Rows
            .OrderByDescending(r => r.PassRate)
            .ThenByDescending(r => r.Average)
            .ToList();

        // Legacy headers are joined verbatim (no escaping) — shared/js/csv.js parity.
        string[] headers = ["الأستاذ", "المادة", "الأقسام", "التلاميذ", "المعدل", "نسبة النجاح", "التصنيف", "فرق الدورتين"];
        StringBuilder builder = new();
        builder.Append('\uFEFF');
        builder.Append(string.Join(",", headers));
        foreach (TeacherPerformanceRow row in sorted)
        {
            builder.Append('\n');
            builder.Append(string.Join(",",
                CsvExporter.EscapeCell(row.TeacherName),
                CsvExporter.EscapeCell(row.Subject),
                row.Sections.Count,
                row.StudentsCount,
                row.Average.ToString("F2", CultureInfo.InvariantCulture),
                row.PassRate.ToString("F1", CultureInfo.InvariantCulture) + "%",
                CsvExporter.EscapeCell(row.Rating),
                row.SemesterDiff is { } diff ? diff.ToString("F2", CultureInfo.InvariantCulture) : "-"));
        }

        string fileName = $"tracking-teachers-performance-{_clock.GetUtcNow().UtcDateTime:yyyy-MM-dd}.csv";
        return (fileName, builder.ToString());
    }

    // ───────────────────────── Row building (buildTeacherRows) ─────────────────────────

    internal sealed class GradeContext
    {
        public required GradeRecord Record { get; init; }
        public double Grade { get; init; }
        public string SubjectRaw { get; init; } = string.Empty;
        public string Subject { get; init; } = string.Empty;
        public string Teacher { get; init; } = string.Empty;
        public int? TeacherId { get; init; }
        public string TeacherKey { get; init; } = string.Empty;
        public string Section { get; init; } = string.Empty;
        public int? ExamNo { get; init; }
        public double? SemesterNumber { get; init; }
    }

    internal sealed class TeacherRow
    {
        public required string TeacherKey { get; init; }
        public required string Teacher { get; init; }
        public double Average { get; set; }
        public double PassRate { get; set; }
        public int GradeCount { get; set; }
        public int StudentsCount { get; set; }
        public required List<string> Sections { get; init; }
        public required List<string> Subjects { get; init; }
        public required List<double> GradeValues { get; init; }
        public required List<GradeContext> Grades { get; init; }
        public double? Sem1Average { get; set; }
        public double? Sem2Average { get; set; }
        public double? SemesterDiff { get; set; }
        public string Rating { get; set; } = string.Empty;

        /// <summary>CSV «المادة» label: the sole subject, «متعددة (N)», or «-».</summary>
        public string SubjectLabel => Subjects.Count switch
        {
            1 => Subjects[0],
            0 => "-",
            _ => $"متعددة ({Subjects.Count})",
        };
    }

    private static List<GradeContext> ToContexts(IReadOnlyList<GradeRecord> rows)
    {
        List<GradeContext> contexts = new(rows.Count);
        foreach (GradeRecord record in rows)
        {
            // loadInitialData: non-numeric grades are dropped entirely.
            if (record.Grade is not { } grade)
            {
                continue;
            }

            string subjectRaw = (record.Subject ?? string.Empty).Trim();
            string teacherRaw = (record.TeacherName ?? string.Empty).Trim();
            string cleanTeacher = TeacherNameSanitizer.Sanitize(teacherRaw);
            int? teacherId = record.TeacherId is > 0 ? record.TeacherId : null;
            string teacherKey = teacherId is { } id
                ? $"id:{id.ToString(CultureInfo.InvariantCulture)}"
                : cleanTeacher.Length > 0 ? $"name:{cleanTeacher}" : string.Empty;
            contexts.Add(new GradeContext
            {
                Record = record,
                Grade = grade,
                SubjectRaw = subjectRaw,
                Subject = SubjectAveraging.NormalizeSubjectName(subjectRaw),
                Teacher = cleanTeacher,
                TeacherId = teacherId,
                TeacherKey = teacherKey,
                Section = (record.Section ?? string.Empty).Trim(),
                ExamNo = ExtractExamNumber(subjectRaw),
                SemesterNumber = ParseSemester(record.Semester),
            });
        }

        return contexts;
    }

    /// <summary>getBaseFilteredGrades: subject (normalized, exact) then semester
    /// (numeric) filter. A non-empty unparseable semester filters everything out —
    /// faithful to Number() NaN semantics.</summary>
    private static List<GradeContext> ApplyBaseFilter(
        IEnumerable<GradeContext> contexts, string? subject, string? semester)
    {
        double? semesterFilter = semester is null || semester.Length == 0 ? null : ParseSemester(semester);
        bool semesterSet = semester is { Length: > 0 };
        List<GradeContext> filtered = [];
        foreach (GradeContext grade in contexts)
        {
            if (subject is { Length: > 0 } && !string.Equals(grade.Subject, subject, StringComparison.Ordinal))
            {
                continue;
            }

            if (semesterSet && (!grade.SemesterNumber.HasValue || grade.SemesterNumber.Value != semesterFilter))
            {
                continue;
            }

            filtered.Add(grade);
        }

        return filtered;
    }

    private static List<TeacherRow> BuildTeacherRows(IReadOnlyList<GradeContext> grades)
    {
        Dictionary<string, Agg> byTeacher = new(StringComparer.Ordinal);
        foreach (GradeContext grade in grades)
        {
            // buildTeacherRows skips grades without a usable teacher identity.
            if (grade.Teacher.Length == 0 || grade.TeacherKey.Length == 0)
            {
                continue;
            }

            if (!byTeacher.TryGetValue(grade.TeacherKey, out Agg? agg))
            {
                agg = new Agg(grade.TeacherKey, grade.Teacher);
                byTeacher[grade.TeacherKey] = agg;
            }

            agg.Sum += grade.Grade;
            agg.Count++;
            if (grade.Grade >= 10)
            {
                agg.Pass++;
            }

            agg.Students.Add(StudentIdentity(grade.Record));
            if (grade.Section.Length > 0)
            {
                agg.Sections.Add(grade.Section);
            }

            if (grade.Subject.Length > 0)
            {
                agg.Subjects.Add(grade.Subject);
            }

            agg.GradeValues.Add(grade.Grade);
            if (grade.SemesterNumber == 1)
            {
                agg.Sem1.Add(grade.Grade);
            }
            else if (grade.SemesterNumber == 2)
            {
                agg.Sem2.Add(grade.Grade);
            }

            agg.Grades.Add(grade);
        }

        return byTeacher.Values.Select(ToRow).ToList();
    }

    private static TeacherRow ToRow(Agg agg)
    {
        double avg = agg.Count > 0 ? agg.Sum / agg.Count : 0;
        double passRate = agg.Count > 0 ? Percentage(agg.Pass, agg.Count) : 0;
        double? sem1 = agg.Sem1.Count > 0 ? agg.Sem1.Average() : null;
        double? sem2 = agg.Sem2.Count > 0 ? agg.Sem2.Average() : null;
        return new TeacherRow
        {
            TeacherKey = agg.TeacherKey,
            Teacher = agg.Teacher,
            Average = avg,
            PassRate = passRate,
            GradeCount = agg.Count,
            StudentsCount = agg.Students.Count,
            Sections = agg.Sections
                .Distinct(StringComparer.Ordinal)
                .OrderBy(s => s, ArabicComparer)
                .ToList(),
            Subjects = agg.Subjects
                .Distinct(StringComparer.Ordinal)
                .OrderBy(s => s, SubjectOrderComparer)
                .ToList(),
            GradeValues = agg.GradeValues,
            Grades = agg.Grades,
            Sem1Average = sem1,
            Sem2Average = sem2,
            SemesterDiff = sem1 is { } a && sem2 is { } b ? b - a : null,
            Rating = Rate(avg, passRate),
        };
    }

    private sealed class Agg(string teacherKey, string teacher)
    {
        public string TeacherKey { get; } = teacherKey;
        public string Teacher { get; } = teacher;
        public double Sum { get; set; }
        public int Count { get; set; }
        public int Pass { get; set; }
        public HashSet<string> Students { get; } = new(StringComparer.Ordinal);
        public HashSet<string> Sections { get; } = new(StringComparer.Ordinal);
        public HashSet<string> Subjects { get; } = new(StringComparer.Ordinal);
        public List<double> GradeValues { get; } = [];
        public List<double> Sem1 { get; } = [];
        public List<double> Sem2 { get; } = [];
        public List<GradeContext> Grades { get; } = [];
    }

    private static TeacherPerformanceRow ToContractRow(TeacherRow row, IReadOnlyList<TeacherRow> rows)
    {
        // renderKpis: rank among peers — same sole subject when the teacher has
        // exactly one subject, otherwise all rows; avg desc then pass rate desc.
        List<TeacherRow> peerRows = PeerRows(row, rows);
        int rank = peerRows
            .OrderByDescending(r => r.Average)
            .ThenByDescending(r => r.PassRate)
            .ToList()
            .FindIndex(r => r.TeacherKey == row.TeacherKey) + 1;

        // renderTeacherCard benchmark: peers whose average does not exceed this
        // teacher's (ties included, self included), 100 when the peer set is a single
        // teacher; Math.round parity = MidpointRounding.AwayFromZero.
        List<TeacherRow> benchmarkPeers = PeerRows(row, rows);
        int beatCount = benchmarkPeers.Count(r => r.Average <= row.Average);
        int benchmark = benchmarkPeers.Count > 1
            ? (int)Math.Round(Percentage(beatCount, benchmarkPeers.Count), MidpointRounding.AwayFromZero)
            : 100;

        (string trend, double? delta, int _, int _, int _) = ComputeTrend(row.Grades);
        return new TeacherPerformanceRow(
            TeacherKey: row.TeacherKey,
            TeacherName: row.Teacher,
            Subject: row.SubjectLabel,
            Sections: row.Sections,
            StudentsCount: row.StudentsCount,
            Average: row.Average,
            PassRate: row.PassRate,
            Sem1Average: row.Sem1Average,
            Sem2Average: row.Sem2Average,
            SemesterDiff: row.SemesterDiff,
            Rating: row.Rating,
            Rank: rank,
            PeerCount: peerRows.Count,
            BenchmarkPercent: benchmark,
            Trend: trend,
            TrendDelta: delta);
    }

    /// <summary>Peers for rank/benchmark: rows sharing the teacher's sole subject,
    /// else every row (renderKpis peerRows / renderTeacherCard sameSubjectRows).</summary>
    private static List<TeacherRow> PeerRows(TeacherRow row, IReadOnlyList<TeacherRow> rows) =>
        row.Subjects.Count == 1
            ? rows.Where(r => r.Subjects.Contains(row.Subjects[0], StringComparer.Ordinal)).ToList()
            : rows.ToList();

    // ───────────────────────── Formulas (§5.7) ─────────────────────────

    /// <summary>getTeacherRating: Excellent ≥14 &amp; ≥85, Good ≥12 &amp; ≥70,
    /// Acceptable ≥10 &amp; ≥50, else needs support. Legacy label «يحتاج دعم».</summary>
    internal static string Rate(double average, double passRate) =>
        (average, passRate) switch
        {
            (_, _) when average >= 14 && passRate >= 85 => "ممتاز",
            (_, _) when average >= 12 && passRate >= 70 => "جيد",
            (_, _) when average >= 10 && passRate >= 50 => "مقبول",
            _ => "يحتاج دعم",
        };

    /// <summary>Legacy percentage(): 0 when the whole is 0.</summary>
    internal static double Percentage(double part, double whole) =>
        whole == 0 ? 0 : part / whole * 100;

    /// <summary>Legacy stdDev: population σ; 0 for fewer than two values.</summary>
    internal static double StdDev(IReadOnlyList<double> values)
    {
        if (values.Count < 2)
        {
            return 0;
        }

        double mean = values.Average();
        double sumSquares = 0;
        foreach (double value in values)
        {
            sumSquares += (value - mean) * (value - mean);
        }

        return Math.Sqrt(sumSquares / values.Count);
    }

    /// <summary>gradeBands doughnut distribution (renderTeacherDistributionChart).
    /// Classifies via GradeBands.Classify so every grade is counted in its canonical band (D-SF7).</summary>
    internal static PerformanceDistribution BuildDistribution(IEnumerable<double> grades)
    {
        int excellent = 0, good = 0, fair = 0, acceptable = 0, insufficient = 0;
        foreach (double grade in grades)
        {
            switch (GradeBands.Classify(grade))
            {
                case GradeBand.Excellent:
                    excellent++;
                    break;
                case GradeBand.Good:
                    good++;
                    break;
                case GradeBand.Average:
                    fair++;
                    break;
                case GradeBand.Pass:
                    acceptable++;
                    break;
                case GradeBand.Poor:
                default:
                    insufficient++;
                    break;
            }
        }

        return new PerformanceDistribution(excellent, good, fair, acceptable, insufficient);
    }

    /// <summary>renderTeacherSectionChart: per-section averages of the selected
    /// teacher's grades («غير محدد» bucket for blank sections), Arabic-sorted,
    /// at most 10 bars, each rounded to 2 decimals.</summary>
    internal static IReadOnlyList<PerformanceSectionBar> BuildSectionBars(IEnumerable<GradeContext> grades)
    {
        Dictionary<string, List<double>> bySection = new(StringComparer.Ordinal);
        foreach (GradeContext grade in grades)
        {
            string section = grade.Section.Length > 0 ? grade.Section : UnspecifiedSection;
            if (!bySection.TryGetValue(section, out List<double>? values))
            {
                values = [];
                bySection[section] = values;
            }

            values.Add(grade.Grade);
        }

        return bySection
            .OrderBy(pair => pair.Key, ArabicComparer)
            .Take(MaxSectionBars)
            .Select(pair => new PerformanceSectionBar(pair.Key, Math.Round(pair.Value.Average(), 2)))
            .ToList();
    }

    /// <summary>renderSemesterCompareChart: with a selected teacher, only that teacher
    /// (nulls preserved so the view can show the legacy «لا تتوفر بيانات…» notes);
    /// otherwise the top-15 |diff| among teachers with both semesters.</summary>
    private static List<PerformanceSemesterCompare> BuildSemesterCompare(
        IReadOnlyList<TeacherRow> rows, TeacherRow? selected)
    {
        if (selected is not null)
        {
            return
            [
                new PerformanceSemesterCompare(selected.Teacher, selected.Sem1Average, selected.Sem2Average, selected.SemesterDiff),
            ];
        }

        return rows
            .Where(r => r.Sem1Average is not null && r.Sem2Average is not null)
            .OrderByDescending(r => Math.Abs(r.SemesterDiff ?? 0))
            .Take(MaxSemesterCompare)
            .Select(r => new PerformanceSemesterCompare(r.Teacher, r.Sem1Average, r.Sem2Average, r.SemesterDiff))
            .ToList();
    }

    /// <summary>renderRadarChart, 0–100 axes: average·5, pass rate, consistency
    /// (1−σ/10)·100 clamped (population σ), sections·20, semester progress
    /// 50+diff·10 clamped (50 when either semester is missing).</summary>
    internal static PerformanceRadar BuildRadar(TeacherRow row)
    {
        double sd = StdDev(row.GradeValues);
        double consistency = Math.Clamp((1 - (sd / 10)) * 100, 0, 100);
        double semesterProgress = row.SemesterDiff is { } diff
            ? Math.Clamp(50 + (diff * 10), 0, 100)
            : 50;
        return new PerformanceRadar(
            Average: Math.Min(100, row.Average * 5),
            PassRate: row.PassRate,
            Consistency: consistency,
            Sections: Math.Min(100, row.Sections.Count * 20),
            SemesterProgress: semesterProgress);
    }

    /// <summary>
    /// renderTeacherTrendChart: group the teacher's grades by student then subject,
    /// keep subjects with ≥2 numbered exams (فرض N), order by exam number (then the
    /// row Id — the rebuilt grades table has no created_at), and classify the mean
    /// of last−first deltas: &gt;+0.5 تحسّن, &lt;−0.5 تراجع, else مستقر. The row delta
    /// is the mean of the qualifying students' deltas (null when none qualifies).
    /// The improved/stable/declined counts back the legacy trend progress bars.
    /// </summary>
    internal static (string Trend, double? Delta, int Improved, int Stable, int Declined) ComputeTrend(
        IReadOnlyList<GradeContext> grades)
    {
        IEnumerable<IGrouping<string, GradeContext>> byStudent = grades
            .Where(g => g.ExamNo is not null)
            .GroupBy(g => StudentIdentity(g.Record), StringComparer.Ordinal);

        int improved = 0, stable = 0, declined = 0;
        double deltaSum = 0;
        int studentCount = 0;
        foreach (IGrouping<string, GradeContext> student in byStudent)
        {
            double totalDelta = 0;
            int subjectCount = 0;
            foreach (IGrouping<string, GradeContext> subject in student.GroupBy(
                g => g.Subject.Length > 0 ? g.Subject : (g.SubjectRaw.Length > 0 ? g.SubjectRaw : "غير محدد"),
                StringComparer.Ordinal))
            {
                if (subject.Count() < 2)
                {
                    continue;
                }

                List<GradeContext> ordered = subject
                    .OrderBy(g => g.ExamNo)
                    .ThenBy(g => g.Record.Id)
                    .ToList();
                totalDelta += ordered[^1].Grade - ordered[0].Grade;
                subjectCount++;
            }

            if (subjectCount == 0)
            {
                continue;
            }

            double delta = totalDelta / subjectCount;
            deltaSum += delta;
            studentCount++;
            if (delta > 0.5)
            {
                improved++;
            }
            else if (delta < -0.5)
            {
                declined++;
            }
            else
            {
                stable++;
            }
        }

        if (studentCount == 0)
        {
            return (string.Empty, null, 0, 0, 0);
        }

        double meanDelta = deltaSum / studentCount;
        string trend = meanDelta > 0.5 ? "تحسّن" : meanDelta < -0.5 ? "تراجع" : "مستقر";
        return (trend, meanDelta, improved, stable, declined);
    }

    /// <summary>studentIdentity: student_id → student_code → «غير محدد» (JS truthiness:
    /// a 0/absent id falls through to the code).</summary>
    internal static string StudentIdentity(GradeRecord record) =>
        record.StudentId is > 0
            ? record.StudentId.Value.ToString(CultureInfo.InvariantCulture)
            : !string.IsNullOrEmpty(record.StudentCode)
                ? record.StudentCode
                : "غير محدد";

    /// <summary>extractExamNumber: «فرض N» anywhere in the raw subject, Arabic-Indic
    /// digits latinized first (toLatinDigits).</summary>
    internal static int? ExtractExamNumber(string? subjectRaw)
    {
        if (string.IsNullOrEmpty(subjectRaw))
        {
            return null;
        }

        string latinized = ToLatinDigits(subjectRaw);
        System.Text.RegularExpressions.Match match =
            System.Text.RegularExpressions.Regex.Match(latinized, @"فرض\s*(\d+)");
        if (!match.Success)
        {
            return null;
        }

        return int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) && value > 0
            ? value
            : null;
    }

    /// <summary>toLatinDigits: Arabic-Indic ٠-٩ → 0-9.</summary>
    internal static string ToLatinDigits(string value) =>
        string.Create(value.Length, value, (span, text) =>
        {
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                span[i] = ch is >= (char)0x0660 and <= (char)0x0669
                    ? (char)('0' + (ch - 0x0660))
                    : ch;
            }
        });

    /// <summary>ParseSemester mirrors Number(grade.semester): null when not finite.</summary>
    private static double? ParseSemester(string? semester) =>
        double.TryParse(
            (semester ?? string.Empty).Trim(),
            NumberStyles.Float,
            CultureInfo.InvariantCulture,
            out double value)
            ? value
            : null;

    private static string FormatSemester(double semester) =>
        semester == Math.Floor(semester)
            ? ((int)semester).ToString(CultureInfo.InvariantCulture)
            : semester.ToString("R", CultureInfo.InvariantCulture);

    // ───────────────────────── Subject options ─────────────────────────

    /// <summary>INVALID_SUBJECT_NAMES (utils.js): junk spreadsheet column headers.</summary>
    private static readonly HashSet<string> InvalidSubjectNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "sheet", "sheet1", "feuil1", "notes", "notescc", "note", "ورقة1", "ورقة",
    };

    /// <summary>SUBJECT_ORDER (js/data/ma-education-labels.js): the official subject
    /// order; unknown subjects follow, alphabetically (compareSubjects).</summary>
    private static readonly string[] SubjectOrder =
    [
        "اللغة العربية",
        "اللغة الفرنسية",
        "اللغة الإنجليزية",
        "اللغة الإسبانية",
        "اللغة الألمانية",
        "اللغة الإيطالية",
        "التاريخ والجغرافيا",
        "الرياضيات",
        "علوم الحياة والأرض",
        "الفيزياء والكيمياء",
        "التربية الإسلامية",
        "التربية البدنية",
        "التربية البدنية والرياضية",
        "المعلوميات",
        "الفلسفة",
        "الترجمة",
        "القانون",
        "المحاسبة والرياضيات المالية",
        "الاقتصاد العام والإحصاء",
        "الاقتصاد والتنظيم الإداري للمقاولات",
        "معلوميات التدبير",
    ];

    /// <summary>Arabic collation for names/sections (localeCompare(…, 'ar')).</summary>
    internal static StringComparer ArabicComparer { get; } =
        StringComparer.Create(new CultureInfo("ar"), ignoreCase: false);

    /// <summary>compareSubjects as an IComparer (official order, then Arabic alphabetical).</summary>
    internal static IComparer<string> SubjectOrderComparer { get; } =
        Comparer<string>.Create(CompareSubjects);

    /// <summary>compareSubjects: official order first, then Arabic alphabetical.</summary>
    internal static int CompareSubjects(string? a, string? b)
    {
        int indexA = SubjectIndex(a);
        int indexB = SubjectIndex(b);
        if (indexA >= 0 && indexB >= 0)
        {
            return indexA.CompareTo(indexB);
        }

        if (indexA >= 0)
        {
            return -1;
        }

        if (indexB >= 0)
        {
            return 1;
        }

        return ArabicComparer.Compare(a, b);
    }

    private static int SubjectIndex(string? subject)
    {
        if (subject is null)
        {
            return -1;
        }

        for (int i = 0; i < SubjectOrder.Length; i++)
        {
            if (string.Equals(SubjectOrder[i], subject, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>buildSubjectOptionsFromGrades: normalized, junk-filtered, deduped,
    /// officially sorted subject names.</summary>
    internal static IReadOnlyList<string> BuildSubjectOptions(IEnumerable<GradeRecord> rows)
    {
        HashSet<string> subjects = new(StringComparer.Ordinal);
        foreach (GradeRecord row in rows)
        {
            if (string.IsNullOrWhiteSpace(row.Subject))
            {
                continue;
            }

            string normalized = SubjectAveraging.NormalizeSubjectName(row.Subject);
            if (normalized.Length > 0 && !InvalidSubjectNames.Contains(normalized))
            {
                subjects.Add(normalized);
            }
        }

        return subjects.OrderBy(s => s, SubjectOrderComparer).ToList();
    }

    // ───────────────────────── Compensation & support ─────────────────────────

    /// <summary>renderCompSupportCharts: exact trimmed-name match over the
    /// compensation and support rows; no selection → the legacy page shows ALL
    /// rows (teacherName falsy), preserved.</summary>
    private async Task<PerformanceCompSupport> BuildCompSupportAsync(
        string? teacherName, string schoolYear, CancellationToken ct)
    {
        IReadOnlyList<CompensationSession> compRows = await _compensation
            .ListByYearAsync(schoolYear, ct).ConfigureAwait(false);
        IReadOnlyList<SupportSession> supportRows = await _support
            .ListByYearAsync(schoolYear, ct).ConfigureAwait(false);

        IEnumerable<CompensationSession> compAll = teacherName is { Length: > 0 }
            ? compRows.Where(r => string.Equals((r.TeacherName ?? string.Empty).Trim(), teacherName, StringComparison.Ordinal))
            : compRows;
        List<CompensationSession> compList = compAll.ToList();
        IEnumerable<SupportSession> supportAll = teacherName is { Length: > 0 }
            ? supportRows.Where(s => string.Equals((s.TeacherName ?? string.Empty).Trim(), teacherName, StringComparison.Ordinal))
            : supportRows;
        List<SupportSession> supportList = supportAll.ToList();

        int done = compList.Count(r => r.Compensated);
        int pending = compList.Count - done;
        int total = done + pending;
        // _buildCompensatedCard pctDone: Math.round, 100 when there is nothing at all.
        int completion = total > 0
            ? (int)Math.Round(Percentage(done, total), MidpointRounding.AwayFromZero)
            : 100;
        string pendingBadge = pending switch
        {
            0 => "لا شيء معلّق",
            <= 2 => "يستوجب المتابعة",
            _ => "يستوجب التدخل",
        };

        double supportHours = supportList.Sum(s => s.DurationHours ?? 0);
        List<string> supportSections = supportList
            .Select(s => string.IsNullOrEmpty(s.Section) ? UnspecifiedSection : s.Section)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        // _buildSupportCard: per-section hours, hours desc, top 6 (the contract's
        // TopSections carries support HOURS in the bar value, not an average).
        IReadOnlyList<PerformanceSectionBar> topSections = supportList
            .GroupBy(
                s => string.IsNullOrEmpty(s.Section) ? UnspecifiedSection : s.Section,
                StringComparer.Ordinal)
            .Select(g => (Section: g.Key, Hours: g.Sum(s => s.DurationHours ?? 0)))
            .OrderByDescending(pair => pair.Hours)
            .Take(MaxSupportBars)
            .Select(pair => new PerformanceSectionBar(pair.Section, Math.Round(pair.Hours, 1)))
            .ToList();

        return new PerformanceCompSupport(
            Done: done,
            Pending: pending,
            CompletionPercent: completion,
            PendingBadge: pendingBadge,
            SupportSessions: supportList.Count,
            SupportHours: supportHours,
            SupportSections: supportSections,
            TopSections: topSections);
    }

    // ───────────────────────── Inspections & activities ─────────────────────────

    /// <summary>renderTeacherActivities: teacher-typed tags matched by id or
    /// normalized name, deduped per note_group, newest first; tag_key 'inspection'
    /// means inspection, anything else is an activity.</summary>
    private async Task<IReadOnlyList<PerformanceActivityItem>> BuildActivitiesAsync(
        TeacherRow? selected, string schoolYear, CancellationToken ct)
    {
        if (selected is null)
        {
            return [];
        }

        int? teacherId = selected.TeacherKey.StartsWith("id:", StringComparison.Ordinal)
            && int.TryParse(selected.TeacherKey.AsSpan(3), NumberStyles.Integer, CultureInfo.InvariantCulture, out int id)
            ? id
            : null;

        // The tag port matches by entity name; query both identity forms and apply
        // the legacy id-or-normalized-name predicate locally so the result is
        // correct regardless of how strictly the adapter matches.
        List<SystemTag> tags = [];
        if (teacherId is { } queryId)
        {
            tags.AddRange(await _tags.ListByEntityNameAsync(
                queryId.ToString(CultureInfo.InvariantCulture), schoolYear, ct).ConfigureAwait(false));
        }

        tags.AddRange(await _tags.ListByEntityNameAsync(selected.Teacher, schoolYear, ct).ConfigureAwait(false));

        string nameKey = TeacherNameSanitizer.NormalizeLoose(selected.Teacher);
        HashSet<string> seenGroups = new(StringComparer.Ordinal);
        List<SystemTag> entries = [];
        foreach (SystemTag tag in tags)
        {
            bool matches = (tag.EntityId is { } tagId && tagId == teacherId)
                || (nameKey.Length > 0
                    && string.Equals(TeacherNameSanitizer.NormalizeLoose(tag.EntityName), nameKey, StringComparison.Ordinal));
            if (!matches)
            {
                continue;
            }

            string groupKey = tag.NoteGroup ?? $"tag-{tag.Id}";
            if (!seenGroups.Add(groupKey))
            {
                continue;
            }

            entries.Add(tag);
        }

        // Legacy sort: tag_date desc, then id desc.
        return entries
            .OrderByDescending(t => t.TagDate)
            .ThenByDescending(t => t.Id)
            .Select(ToActivityItem)
            .ToList();
    }

    private static PerformanceActivityItem ToActivityItem(SystemTag tag)
    {
        (string _, string title) = ParseTagDetails(tag.Details);
        string note = System.Text.RegularExpressions.Regex
            .Replace(tag.NoteText ?? string.Empty, @"\[id:\d+\]", string.Empty)
            .Trim();
        return new PerformanceActivityItem(
            Date: tag.TagDate,
            Kind: string.Equals(tag.TagKey, InspectionTagKey, StringComparison.Ordinal) ? "inspection" : "activity",
            Title: title.Length > 0 ? title : tag.TagLabel,
            Details: note.Length > 0 ? note : null);
    }

    /// <summary>_parseTagDetails: "time::HH:MM|title" → (time, title); any other
    /// non-empty value is the title itself.</summary>
    internal static (string Time, string Title) ParseTagDetails(string? details)
    {
        string raw = (details ?? string.Empty).Trim();
        if (raw.Length == 0)
        {
            return (string.Empty, string.Empty);
        }

        if (!raw.StartsWith("time::", StringComparison.Ordinal))
        {
            return (string.Empty, raw);
        }

        int pipe = raw.IndexOf('|', StringComparison.Ordinal);
        string time = raw[6..(pipe > 0 ? pipe : raw.Length)];
        string title = pipe > 0 ? raw[(pipe + 1)..].Trim() : string.Empty;
        return (time, title);
    }

    // ───────────────────────── Scope binding ─────────────────────────

    /// <summary>Year/cycle binding: the active year from ISchoolYearProvider and the
    /// actor's cycle win; the call's values are the fallback, and both-empty fails
    /// closed (D-RF21: reads are cycle-scoped like grades.getAll).</summary>
    private async Task<(string Year, string Cycle)> ResolveScopeAsync(
        string? schoolYear, string? cycleCode, CancellationToken ct)
    {
        string? active = await _schoolYears.GetActiveAsync(ct).ConfigureAwait(false);
        string year = FirstNonEmpty(active, schoolYear)
            ?? throw new ApplicationValidationException("السنة الدراسية غير محددة");
        string cycle = FirstNonEmpty(_actor.Current.CycleCode, cycleCode)
            ?? throw new AuthorizationException(AuthorizationErrorCodes.CycleRequired, string.Empty);
        return (year, cycle);
    }

    private static string? FirstNonEmpty(string? first, string? second)
    {
        if (!string.IsNullOrWhiteSpace(first))
        {
            return first.Trim();
        }

        return string.IsNullOrWhiteSpace(second) ? null : second.Trim();
    }
}
