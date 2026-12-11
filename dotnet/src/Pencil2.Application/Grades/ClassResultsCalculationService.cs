using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Pencil2.Application.Auth;
using Pencil2.Application.StageRules;
using Pencil2.Application.Students;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Students;

namespace Pencil2.Application.Grades;

public sealed class ClassResultsCalculationService : IClassResultsCalculationService
{
    private static readonly CultureInfo ArabicCulture = CultureInfo.GetCultureInfo("ar-MA");

    private static readonly JsonSerializerOptions DigestJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly string[] ExcludedExamMarkers =
    [
        "UNIFIED",
        "LOCAL_EXAM",
        "REGIONAL_EXAM",
        "NATIONAL_EXAM",
    ];

    internal const string CohortFingerprintVersionPrefix = "v2:";

    private readonly IGradeStore _gradeStore;
    private readonly IStageRuleSetStore _ruleStore;
    private readonly IStudentRepository? _students;
    private readonly ISectionLevelProvider? _sectionLevels;
    private readonly TimeProvider _clock;

    public ClassResultsCalculationService(
        IGradeStore gradeStore,
        IStageRuleSetStore ruleStore,
        IStudentRepository? students = null,
        ISectionLevelProvider? sectionLevels = null,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(gradeStore);
        ArgumentNullException.ThrowIfNull(ruleStore);
        _gradeStore = gradeStore;
        _ruleStore = ruleStore;
        _students = students;
        _sectionLevels = sectionLevels;
        _clock = clock ?? TimeProvider.System;
    }

    [ReadOnlyOperation("Pure results calculation from grade store, stage rules, and student roster; performs no persistence writes.")]
    public async Task<ClassResultsOutput> ComputeGradeGroupedResultsAsync(
        ClassResultsQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        if (!string.IsNullOrWhiteSpace(query.ReferenceDateText)
            && CalculationReferenceDate.TryParseDate(query.ReferenceDateText) is null)
        {
            return new ClassResultsOutput(
                Rows: [],
                ReferenceDateSelection: null,
                ReferenceDateLabel: "تاريخ غير صالح",
                IsInvalidReferenceDate: true,
                RulesAvailable: false,
                PolicyAvailable: false,
                OfficialExportBlocked: true,
                RuleSet: null,
                StudentLookupException: null);
        }

        CalculationReferenceDateSelection? selection =
            CalculationReferenceDate.Resolve(query.SchoolYear, query.ReferenceDate, _clock);
        string referenceDateLabel = selection?.DisplayText ?? "تاريخ المرجعية غير محدد";

        DateOnly? date = selection?.Date;
        RuleSetPayload? rules = date is { } d
            ? await _ruleStore.GetForPreviewAsync(query.SchoolYear, query.CycleCode, d, ct).ConfigureAwait(false)
            : null;

        if (rules?.ReferencePreviewLabel is { } previewLabel)
        {
            referenceDateLabel += " · " + previewLabel;
        }

        // Complete scoped read (data school year + education cycle + optional section),
        // replacing the old page-one request whose page size the store clamps to 500 and
        // which silently dropped the tail of the grade input. A read error or a partial
        // load (rows vs. reported total) is known incomplete input: fail closed.
        GradePage page;
        Exception? gradeReadException = null;
        try
        {
            page = await _gradeStore.ListScopedAsync(
                query.SchoolYear, query.CycleCode, query.ClassName, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            gradeReadException = ex;
            page = new GradePage { Total = -1, Rows = [] };
        }

        bool gradeReadIncomplete = gradeReadException is not null
            || page.Total < 0
            || page.Rows.Count != page.Total;
        if (gradeReadIncomplete && gradeReadException is null)
        {
            gradeReadException = new InvalidOperationException(
                $"The scoped grade read loaded {page.Rows.Count} of {page.Total} grade records.");
        }

        Dictionary<string, Student> studentMap = new(StringComparer.OrdinalIgnoreCase);
        string? requestedSection = string.IsNullOrWhiteSpace(query.ClassName)
            ? null
            : query.ClassName.Trim();
        Exception? lookupException = null;
        bool hasUnmatchedRosterStudents = false;
        bool rosterReadSucceeded = false;
        if (_students is not null
            && !string.IsNullOrWhiteSpace(query.SchoolYear)
            && !string.IsNullOrWhiteSpace(query.CycleCode))
        {
            try
            {
                IReadOnlyList<Student> studentList =
                    await _students.ListByYearAsync(query.SchoolYear, query.CycleCode, ct).ConfigureAwait(false);
                foreach (Student s in studentList.Where(s =>
                    requestedSection is null
                    || string.Equals(
                        s.Section?.Trim(),
                        requestedSection,
                        StringComparison.OrdinalIgnoreCase)))
                {
                    studentMap[s.Code] = s;
                }

                rosterReadSucceeded = true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                lookupException = ex;
            }
        }

        Exception? sectionLevelReadException = null;
        IReadOnlyDictionary<string, string> sectionLevelMap =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (_sectionLevels is not null
            && !string.IsNullOrWhiteSpace(query.SchoolYear)
            && !string.IsNullOrWhiteSpace(query.CycleCode))
        {
            try
            {
                sectionLevelMap = await _sectionLevels
                    .GetLevelsAsync(query.SchoolYear, query.CycleCode, ct)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                sectionLevelReadException = ex;
                lookupException ??= ex;
            }
        }

        var sectionLevels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach ((string section, string level) in sectionLevelMap)
        {
            sectionLevels.TryAdd(section, level);
        }

        foreach (Student student in studentMap.Values)
        {
            if (student.Section?.Trim() is { Length: > 0 } section
                && (!sectionLevels.TryGetValue(section, out string? level) || level.Length == 0))
            {
                sectionLevels[section] = ResolveLevelCode(student, section, query.CycleCode, sectionLevelMap);
            }
        }

        // Opt-in diagnostic roster (Massar comparison): every student from a
        // successful roster read, including students without any grades.
        // Ordinary queries keep the empty default and pay nothing for this.
        IReadOnlyList<MassarComparisonRosterStudent> comparisonRoster =
            query.IncludeAssessmentDetails && rosterReadSucceeded
                ? studentMap.Values
                    .Select(s => new MassarComparisonRosterStudent(
                        s.Code,
                        s.FullName,
                        string.IsNullOrWhiteSpace(s.Section) ? null : s.Section.Trim(),
                        NullIfWhiteSpace(ResolveLevelCode(
                            s, s.Section?.Trim() ?? string.Empty, query.CycleCode, sectionLevelMap))))
                    .ToList()
                : [];

        CalculationPolicy? policy = rules?.CalculationPolicy;
        bool rulesAvailable = rules is { HasGradingRules: true };
        bool policyAvailable = policy is not null;
        bool blocked = !rulesAvailable || !policyAvailable || selection?.IsHistoricalDefault == true
            || gradeReadIncomplete || rules?.ReferencePreviewLabel is not null;

        var rows = new List<ComputedStudentResult>();
        IReadOnlyList<GradeRecord> completeGrades = gradeReadIncomplete ? [] : page.Rows;
        foreach (IGrouping<string, GradeRecord> group in completeGrades
            .Where(r => !IsExcludedUnifiedExamGrade(r))
            .GroupBy(r => r.StudentCode))
        {
            if (!studentMap.TryGetValue(group.Key, out Student? student) && _students is not null)
            {
                hasUnmatchedRosterStudents = true;
            }

            string section = !string.IsNullOrWhiteSpace(student?.Section)
                ? student.Section.Trim()
                : ResolveGradeSection(group, requestedSection);
            string levelCode = ResolveLevelCode(student, section, query.CycleCode, sectionLevelMap);
            string? branch = BranchDetection.DetectBranch(section);
            var context = new GradingContextInput
            {
                SchoolYear = query.SchoolYear,
                CycleCode = query.CycleCode,
                Section = section,
                LevelCode = levelCode,
                StreamCode = branch,
                RuleSet = rules,
            };

            var (averages, annualSubjectAverages, assessmentDetails) =
                StudentAverages.ComputeStudentAveragesForResults(group, branch, context, query.IncludeAssessmentDetails);
            if (policy is null)
            {
                averages = averages with
                {
                    Incomplete = true,
                    Metadata = averages.Metadata with
                    {
                        Status = "incomplete",
                        OfficialExportBlocked = true,
                        Code = StageRuleErrorCodes.RulesUnavailable,
                    },
                };
            }

            ThresholdBandResult? mention = averages.General is { } g ? policy?.Mention(g) : null;
            ThresholdBandResult? comment = averages.General is { } g2 ? policy?.Comment(g2) : null;

            blocked |= averages.Metadata.OfficialExportBlocked
                || averages.Incomplete
                || (averages.General is not null && (mention?.Ok != true || comment?.Ok != true));

            string digest = ComputeInputSnapshotHash(
                query.SchoolYear,
                query.CycleCode,
                termCode: "2",
                group.Key,
                section,
                levelCode,
                rules,
                selection,
                group);

            rows.Add(new ComputedStudentResult(
                StudentId: student?.Id,
                StudentCode: group.Key,
                StudentName: student?.FullName ?? string.Empty,
                Section: section,
                LevelCode: levelCode,
                Status: student?.Status,
                Term1Average: averages.Term1,
                Term2Average: averages.Term2,
                GeneralAverage: averages.General,
                Term1Text: GradeValues.FormatResultAverage(averages.Term1, query.CycleCode),
                Term2Text: GradeValues.FormatResultAverage(averages.Term2, query.CycleCode),
                GeneralText: GradeValues.FormatResultAverage(averages.General, query.CycleCode),
                Mention: mention?.Ok == true ? mention.Label : null,
                Comment: comment?.Ok == true ? comment.Label : null,
                PassingText: averages.General is { } average && policy is not null
                    ? policy.IsPassing(average) ? "ناجح" : "غير ناجح"
                    : null,
                Metadata: averages.Metadata,
                IsIncomplete: averages.Incomplete,
                HasGrades: HasEnteredMarks(group),
                MissingReasons: [],
                InputSnapshotHash: digest)
            {
                ZeroAssessments = FindZeroAssessments(group),
                AssessmentDetails = assessmentDetails,
                AnnualSubjectAverages = annualSubjectAverages,
            });
        }

        if (hasUnmatchedRosterStudents && lookupException is null)
        {
            lookupException = new InvalidOperationException(
                "One or more grade records could not be matched to the scoped student roster.");
        }

        bool officialExportBlocked = blocked
            || lookupException is not null
            || gradeReadIncomplete
            || !ExportGates.IsOfficialExportAllowed(false, blocked);

        return new ClassResultsOutput(
            Rows: rows,
            ReferenceDateSelection: selection,
            ReferenceDateLabel: referenceDateLabel,
            IsInvalidReferenceDate: false,
            RulesAvailable: rulesAvailable,
            PolicyAvailable: policyAvailable,
            OfficialExportBlocked: officialExportBlocked,
            RuleSet: rules,
            StudentLookupException: lookupException,
            GradeReadException: gradeReadException)
        {
            SectionLevels = sectionLevels,
            ComparisonRoster = comparisonRoster,
            SectionLevelReadException = sectionLevelReadException,
        };
    }

    [ReadOnlyOperation("Pure cohort results and ranking calculation; performs no persistence writes.")]
    public async Task<ClassCohortResultsOutput> ComputeCohortCouncilResultsAsync(
        ClassCohortResultsQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.TermCode is not ("1" or "2"))
        {
            throw new ArgumentOutOfRangeException(nameof(query), "TermCode must be '1' or '2'.");
        }

        if (!string.IsNullOrWhiteSpace(query.ReferenceDateText)
            && CalculationReferenceDate.TryParseDate(query.ReferenceDateText) is null)
        {
            return new ClassCohortResultsOutput(
                Rows: [],
                ReferenceDateSelection: null,
                ReferenceDateLabel: "تاريخ غير صالح",
                IsInvalidReferenceDate: true,
                RulesAvailable: false,
                PolicyAvailable: false,
                OfficialExportBlocked: true,
                RuleSet: null);
        }

        CalculationReferenceDateSelection? selection =
            CalculationReferenceDate.Resolve(query.SchoolYear, query.ReferenceDate, _clock);
        string referenceDateLabel = selection?.DisplayText ?? "تاريخ المرجعية غير محدد";

        DateOnly? date = selection?.Date;
        RuleSetPayload? rules = date is { } d && !string.IsNullOrWhiteSpace(query.CycleCode)
            ? await _ruleStore.GetForCalculationAsync(query.SchoolYear, query.CycleCode, d, ct).ConfigureAwait(false)
            : null;

        CalculationPolicy? policy = rules?.CalculationPolicy;
        bool rulesAvailable = rules is { HasActiveSet: true };
        bool policyAvailable = policy is not null;

        if (_students is null
            || string.IsNullOrWhiteSpace(query.SchoolYear)
            || string.IsNullOrWhiteSpace(query.CycleCode))
        {
            return new ClassCohortResultsOutput(
                Rows: [],
                ReferenceDateSelection: selection,
                ReferenceDateLabel: referenceDateLabel,
                IsInvalidReferenceDate: false,
                RulesAvailable: rulesAvailable,
                PolicyAvailable: policyAvailable,
                OfficialExportBlocked: true,
                RuleSet: rules);
        }

        IReadOnlyList<Student> allStudents =
            await _students.ListByYearAsync(query.SchoolYear, query.CycleCode, ct).ConfigureAwait(false);
        IReadOnlyDictionary<string, string> sectionLevelMap = _sectionLevels is not null
            ? await _sectionLevels.GetLevelsAsync(query.SchoolYear, query.CycleCode, ct).ConfigureAwait(false)
            : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        IReadOnlyList<GradeRecord> allGrades =
            await _gradeStore.ListByYearAsync(query.SchoolYear, query.CycleCode, ct).ConfigureAwait(false);

        Dictionary<string, List<GradeRecord>> gradesByStudent = allGrades
            .Where(g => !IsExcludedUnifiedExamGrade(g))
            .GroupBy(g => (g.StudentCode ?? string.Empty).Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        var computed = new List<CohortDraftRow>(allStudents.Count);
        foreach (Student student in allStudents)
        {
            string section = student.Section?.Trim() ?? string.Empty;
            string levelCode = ResolveLevelCode(student, section, query.CycleCode, sectionLevelMap);
            string? branch = BranchDetection.DetectBranch(section);

            var context = new GradingContextInput
            {
                SchoolYear = query.SchoolYear,
                CycleCode = query.CycleCode,
                Section = section,
                LevelCode = levelCode,
                StreamCode = branch,
                RuleSet = rules,
            };

            IReadOnlyList<GradeRecord> studentGrades = gradesByStudent.TryGetValue(student.Code, out List<GradeRecord>? list)
                ? list
                : Array.Empty<GradeRecord>();

            // Calculation input includes justified absences so a winning
            // absence masks a stale legacy mark for the same assessment;
            // entered-only counts below keep has-term/count semantics.
            List<GradeRecord> term1Grades = studentGrades
                .Where(g => StudentGradeIdentity.TrySemester(g.Semester) == 1 && StudentAverages.IsEnteredOrJustified(g))
                .ToList();
            List<GradeRecord> term2Grades = studentGrades
                .Where(g => StudentGradeIdentity.TrySemester(g.Semester) == 2 && StudentAverages.IsEnteredOrJustified(g))
                .ToList();
            int term1EnteredCount = term1Grades.Count(g => GradeValues.IsGradeEntered(g.Grade));
            int term2EnteredCount = term2Grades.Count(g => GradeValues.IsGradeEntered(g.Grade));

            TermAverageResult term1Result = StudentAverages.ComputeTermAverage(term1Grades, branch, context);
            TermAverageResult term2Result = StudentAverages.ComputeTermAverage(term2Grades, branch, context);
            StudentAveragesResult averages =
                StudentAverages.ComposeStudentAverages(term1Result, term2Result, context);
            if (policy is null)
            {
                averages = averages with
                {
                    Incomplete = true,
                    Metadata = averages.Metadata with
                    {
                        Status = "incomplete",
                        OfficialExportBlocked = true,
                        Code = StageRuleErrorCodes.RulesUnavailable,
                    },
                };
            }

            bool hasTerm1 = term1EnteredCount > 0 && HasEnteredMarks(term1Grades);
            bool hasTerm2 = term2EnteredCount > 0 && HasEnteredMarks(term2Grades);
            bool term1Incomplete = !hasTerm1 || term1Result.Incomplete || term1Result.Value is null || policy is null;
            bool term2Incomplete = !hasTerm2 || term2Result.Incomplete || term2Result.Value is null || policy is null;

            double? targetAverage = query.TermCode == "1" ? averages.Term1 : averages.General;
            ThresholdBandResult? mention = targetAverage is { } avg1 ? policy?.Mention(avg1) : null;
            ThresholdBandResult? comment = targetAverage is { } avg2 ? policy?.Comment(avg2) : null;

            List<string> missingReasons = BuildMissingReasons(
                query.TermCode,
                student.Status,
                hasTerm1,
                hasTerm2,
                term1Result,
                term2Result,
                rulesAvailable,
                policyAvailable,
                selection,
                mention);

            bool isActive = student.Status == StudentStatus.Active;
            bool termInputsComplete = query.TermCode == "1"
                ? !term1Incomplete
                : !term1Incomplete && !term2Incomplete && !averages.Incomplete && averages.General is not null;

            bool eligibleForRanking = isActive && rulesAvailable && policyAvailable && termInputsComplete && targetAverage is not null;
            bool eligibleForApproval = eligibleForRanking && selection?.IsHistoricalDefault != true;

            string? ineligibilityReason = null;
            if (!eligibleForApproval)
            {
                ineligibilityReason = missingReasons.Count > 0
                    ? string.Join("؛ ", missingReasons)
                    : "بيانات أو قواعد غير مكتملة للاعتماد الرسمي.";
            }

            var baseRow = new ComputedStudentResult(
                StudentId: student.Id,
                StudentCode: student.Code,
                StudentName: student.FullName,
                Section: section,
                LevelCode: levelCode,
                Status: student.Status,
                Term1Average: averages.Term1,
                Term2Average: averages.Term2,
                GeneralAverage: averages.General,
                Term1Text: GradeValues.FormatResultAverage(averages.Term1, query.CycleCode),
                Term2Text: GradeValues.FormatResultAverage(averages.Term2, query.CycleCode),
                GeneralText: GradeValues.FormatResultAverage(averages.General, query.CycleCode),
                Mention: mention?.Ok == true ? mention.Label : null,
                Comment: comment?.Ok == true ? comment.Label : null,
                PassingText: targetAverage is { } avgForPass && policy is not null
                    ? policy.IsPassing(avgForPass) ? "ناجح" : "غير ناجح"
                    : null,
                Metadata: averages.Metadata,
                IsIncomplete: query.TermCode == "1" ? term1Incomplete : (term1Incomplete || term2Incomplete || averages.Incomplete),
                HasGrades: hasTerm1 || hasTerm2,
                MissingReasons: missingReasons,
                InputSnapshotHash: string.Empty);

            computed.Add(new CohortDraftRow(
                Base: baseRow,
                TargetAverage: targetAverage,
                Term1Incomplete: term1Incomplete,
                Term2Incomplete: term2Incomplete,
                HasTerm1Grades: hasTerm1,
                HasTerm2Grades: hasTerm2,
                GradeCount: term1EnteredCount + term2EnteredCount,
                EligibleForRanking: eligibleForRanking,
                EligibleForApproval: eligibleForApproval,
                IneligibilityReason: ineligibilityReason,
                MissingReasons: missingReasons,
                StudentGrades: studentGrades));
        }

        // Compute class and level ranks across the ENTIRE eligible cohort before section filtering.
        Dictionary<string, RankInfo> classRanks = ComputeCompetitionRanks(
            computed.Where(r => r.EligibleForRanking && !string.IsNullOrWhiteSpace(r.Base.Section)),
            r => r.Base.Section!);
        Dictionary<string, RankInfo> levelRanks = ComputeCompetitionRanks(
            computed.Where(r => r.EligibleForRanking && !string.IsNullOrWhiteSpace(r.Base.LevelCode)),
            r => r.Base.LevelCode!);

        string? requestedSection = string.IsNullOrWhiteSpace(query.SectionCode)
            ? null
            : query.SectionCode.Trim();

        List<ComputedCohortStudentResult> finalRows = computed
            .Where(r => requestedSection is null || string.Equals(r.Base.Section, requestedSection, StringComparison.OrdinalIgnoreCase))
            .OrderBy(r => r.Base.Section ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.Base.StudentName, StringComparer.Create(ArabicCulture, ignoreCase: true))
            .ThenBy(r => r.Base.StudentCode, StringComparer.OrdinalIgnoreCase)
            .Select(r =>
            {
                classRanks.TryGetValue(r.Base.StudentCode, out RankInfo classRank);
                levelRanks.TryGetValue(r.Base.StudentCode, out RankInfo levelRank);

                IEnumerable<GradeRecord> hashGrades = query.TermCode == "1"
                    ? r.StudentGrades.Where(g => StudentGradeIdentity.TrySemester(g.Semester) == 1)
                    : r.StudentGrades;
                string inputHash = ComputeInputSnapshotHash(
                    query.SchoolYear,
                    query.CycleCode,
                    query.TermCode,
                    r.Base.StudentCode,
                    r.Base.Section,
                    r.Base.LevelCode,
                    rules,
                    selection,
                    hashGrades);
                string cohortFingerprint = ComputeCohortResultFingerprint(
                    inputHash,
                    classRank,
                    levelRank);
                return new ComputedCohortStudentResult(
                    Student: r.Base with { InputSnapshotHash = inputHash },
                    Term1Incomplete: r.Term1Incomplete,
                    Term2Incomplete: r.Term2Incomplete,
                    HasTerm1Grades: r.HasTerm1Grades,
                    HasTerm2Grades: r.HasTerm2Grades,
                    GradeCount: r.GradeCount,
                    ClassRank: classRank.Rank,
                    ClassCohortSize: classRank.CohortSize,
                    IsClassTie: classRank.IsTie,
                    LevelRank: levelRank.Rank,
                    LevelCohortSize: levelRank.CohortSize,
                    IsLevelTie: levelRank.IsTie,
                    IsEligibleForOfficialDecision: r.EligibleForApproval,
                    IneligibilityReason: r.IneligibilityReason,
                    TermMissingReasons: r.MissingReasons,
                    TermInputSnapshotHash: cohortFingerprint);
            })
            .ToList();

        bool officialExportBlocked = !rulesAvailable
            || !policyAvailable
            || selection?.IsHistoricalDefault == true
            || finalRows.Any(r => !r.IsEligibleForOfficialDecision);

        return new ClassCohortResultsOutput(
            Rows: finalRows,
            ReferenceDateSelection: selection,
            ReferenceDateLabel: referenceDateLabel,
            IsInvalidReferenceDate: false,
            RulesAvailable: rulesAvailable,
            PolicyAvailable: policyAvailable,
            OfficialExportBlocked: officialExportBlocked,
            RuleSet: rules);
    }

    private static bool HasEnteredMarks(IEnumerable<GradeRecord> grades) =>
        (grades.Any(StudentAverages.IsJustifiedAbsence)
            ? StudentGradeIdentity.Deduplicate(grades.Where(StudentAverages.IsEnteredOrJustified))
            : grades).Any(grade => GradeValues.IsGradeEntered(grade.Grade));

    private static ZeroAssessment[] FindZeroAssessments(IEnumerable<GradeRecord> grades)
    {
        if (!grades.Any(grade => grade.Grade == 0))
        {
            return [];
        }

        var zeroExams = StudentGradeIdentity.Deduplicate(grades.Where(StudentAverages.IsEnteredOrJustified))
            .Where(grade => grade.Grade == 0
                && StudentGradeIdentity.NormalizeSemester(grade.Semester) is "1" or "2"
                && StudentGradeIdentity.ResolveAssessment(grade) is null or "EXAM_1" or "EXAM_2" or "EXAM_3" or "EXAM_4");

        return StudentGradeIdentity.GroupBySubject(zeroExams)
            .SelectMany(group => group.Grades.Select(grade =>
                new ZeroAssessment(group.Subject, StudentGradeIdentity.NormalizeSemester(grade.Semester))))
            .ToArray();
    }

    internal static bool IsExcludedUnifiedExamGrade(GradeRecord record)
    {
        if (record is null)
        {
            return true;
        }

        string assessment = (record.Assessment ?? string.Empty).Trim();
        if (assessment.Length > 0)
        {
            foreach (string marker in ExcludedExamMarkers)
            {
                if (assessment.StartsWith(marker, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        string subject = (record.Subject ?? string.Empty).Trim();
        if (subject.Contains("الامتحان الموحد", StringComparison.OrdinalIgnoreCase)
            || subject.Contains("الموحد المحلي", StringComparison.OrdinalIgnoreCase)
            || subject.Contains("الامتحان الجهوي", StringComparison.OrdinalIgnoreCase)
            || subject.Contains("الامتحان الوطني", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    private static List<string> BuildMissingReasons(
        string termCode,
        StudentStatus status,
        bool hasTerm1,
        bool hasTerm2,
        TermAverageResult term1Result,
        TermAverageResult term2Result,
        bool rulesAvailable,
        bool policyAvailable,
        CalculationReferenceDateSelection? selection,
        ThresholdBandResult? mention)
    {
        var reasons = new List<string>();
        if (status != StudentStatus.Active)
        {
            reasons.Add("وضعية التلميذ غير نشط");
        }

        if (!rulesAvailable || !policyAvailable)
        {
            reasons.Add("قواعد الحساب غير متوفرة لهذه السنة/السلك");
        }

        if (selection?.IsHistoricalDefault == true)
        {
            reasons.Add("يتطلب تحديد تاريخ حساب صريح للسنة السابقة");
        }

        if (termCode == "1")
        {
            if (!hasTerm1)
            {
                reasons.Add("لا توجد نقط مسجلة في الدورة الأولى");
            }
            else if (term1Result.Incomplete)
            {
                reasons.Add(term1Result.Code == StageRuleErrorCodes.RulesUnavailable
                    ? "قواعد الحساب غير متوفرة للدورة الأولى"
                    : "ناقص معامل أو نسبة تقييم في الدورة الأولى");
            }
        }
        else
        {
            if (!hasTerm1 && !hasTerm2)
            {
                reasons.Add("لا توجد نقط مسجلة في الدورتين");
            }
            else
            {
                if (!hasTerm1)
                {
                    reasons.Add("نقط الدورة الأولى غير مسجلة (المعدل العام أولي)");
                }
                else if (term1Result.Incomplete)
                {
                    reasons.Add("ناقص معامل أو نسبة تقييم في الدورة الأولى");
                }

                if (!hasTerm2)
                {
                    reasons.Add("نقط الدورة الثانية غير مسجلة (المعدل العام أولي)");
                }
                else if (term2Result.Incomplete)
                {
                    reasons.Add("ناقص معامل أو نسبة تقييم في الدورة الثانية");
                }
            }
        }

        if (mention is { Ok: false, Code: StageRuleErrorCodes.MissingRule })
        {
            reasons.Add(StageThresholds.MentionUnavailableNotice);
        }

        return reasons;
    }

    private static Dictionary<string, RankInfo> ComputeCompetitionRanks(
        IEnumerable<CohortDraftRow> eligibleRows,
        Func<CohortDraftRow, string> groupSelector)
    {
        var ranks = new Dictionary<string, RankInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (IGrouping<string, CohortDraftRow> cohort in eligibleRows.GroupBy(groupSelector, StringComparer.OrdinalIgnoreCase))
        {
            List<CohortDraftRow> ordered = cohort
                .OrderByDescending(r => GradeValues.Round2(r.TargetAverage!.Value))
                .ThenBy(r => r.Base.StudentName, StringComparer.Create(ArabicCulture, ignoreCase: true))
                .ThenBy(r => r.Base.StudentCode, StringComparer.OrdinalIgnoreCase)
                .ToList();

            Dictionary<double, int> scoreCounts = ordered
                .GroupBy(r => GradeValues.Round2(r.TargetAverage!.Value))
                .ToDictionary(g => g.Key, g => g.Count());

            int cohortSize = ordered.Count;
            double? previousScore = null;
            int currentRank = 0;

            for (int i = 0; i < ordered.Count; i++)
            {
                CohortDraftRow row = ordered[i];
                double rounded = GradeValues.Round2(row.TargetAverage!.Value);
                if (previousScore is null || rounded < previousScore.Value)
                {
                    currentRank = i + 1;
                    previousScore = rounded;
                }

                bool isTie = scoreCounts[rounded] > 1;
                ranks[row.Base.StudentCode] = new RankInfo(currentRank, cohortSize, isTie);
            }
        }

        return ranks;
    }

    private static string? NullIfWhiteSpace(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string ResolveLevelCode(
        Student? student,
        string section,
        string cycleCode,
        IReadOnlyDictionary<string, string> sectionLevelMap) =>
        GradingContextBuilder.ResolveLevelCode(student?.Level, section, cycleCode, sectionLevelMap);

    private static string ResolveGradeSection(
        IEnumerable<GradeRecord> grades,
        string? requestedSection) =>
        GradingContextBuilder.ResolveGradeSection(grades, requestedSection);

    private static string ComputeInputSnapshotHash(
        string schoolYear,
        string cycleCode,
        string termCode,
        string studentCode,
        string? section,
        string? levelCode,
        RuleSetPayload? rules,
        CalculationReferenceDateSelection? selection,
        IEnumerable<GradeRecord> grades)
    {
        var canonicalGrades = grades
            .OrderBy(g => g.Semester ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(g => g.SubjectCode ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .ThenBy(g => g.Subject ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(g => g.Assessment ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .ThenBy(g => g.Id)
            .Select(g => new
            {
                g.Id,
                Semester = g.Semester?.Trim(),
                Subject = g.Subject?.Trim(),
                SubjectCode = g.SubjectCode?.Trim(),
                Assessment = g.Assessment?.Trim(),
                Grade = g.Grade,
                Absence = g.Absence?.Trim(),
            })
            .ToArray();

        var payload = new
        {
            schoolYear,
            cycleCode,
            termCode,
            studentCode,
            section = section?.Trim(),
            levelCode = levelCode?.Trim(),
            ruleSetId = rules?.RuleSet?.Id,
            ruleRevision = rules?.RuleSet?.Revision,
            policyRuleSetId = rules?.CalculationPolicy?.RuleSetId,
            policyRevision = rules?.CalculationPolicy?.Revision,
            referenceDate = selection?.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            referenceDateSource = selection?.SourceKind,
            grades = canonicalGrades,
        };

        string json = JsonSerializer.Serialize(payload, DigestJsonOptions);
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(json));
        return Convert.ToHexStringLower(hash);
    }

    private static string ComputeCohortResultFingerprint(
        string studentInputSnapshotHash,
        RankInfo classRank,
        RankInfo levelRank)
    {
        var payload = new
        {
            version = 2,
            studentInputSnapshotHash,
            classRank = classRank.Rank,
            classCohortSize = classRank.CohortSize,
            isClassTie = classRank.IsTie,
            levelRank = levelRank.Rank,
            levelCohortSize = levelRank.CohortSize,
            isLevelTie = levelRank.IsTie,
        };

        string json = JsonSerializer.Serialize(payload, DigestJsonOptions);
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(json));
        return CohortFingerprintVersionPrefix + Convert.ToHexStringLower(hash);
    }

    private sealed record CohortDraftRow(
        ComputedStudentResult Base,
        double? TargetAverage,
        bool Term1Incomplete,
        bool Term2Incomplete,
        bool HasTerm1Grades,
        bool HasTerm2Grades,
        int GradeCount,
        bool EligibleForRanking,
        bool EligibleForApproval,
        string? IneligibilityReason,
        IReadOnlyList<string> MissingReasons,
        IReadOnlyList<GradeRecord> StudentGrades);

    private readonly record struct RankInfo(int? Rank, int CohortSize, bool IsTie);
}
