using System.Globalization;
using Pencil2.Application.Auth;
using Pencil2.Application.ImportCenter.Fet;
using Pencil2.Application.StageRules;
using Pencil2.Application.Students;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;

namespace Pencil2.Application.Grades;

public sealed class ContinuousAssessmentMarksService : IContinuousAssessmentMarksQuery
{
    private static readonly StringComparer Arabic = StringComparer.Create(CultureInfo.GetCultureInfo("ar-MA"), ignoreCase: true);
    private const string ChooseFilters = "اختر القسم والدورة والمادة.";
    private const string GradeReadFailedText = "تعذر قراءة سجلات النقط.";
    private const string RulesUnavailableText = "قواعد الحساب غير متوفرة لهذه السنة.";
    private const string ExamCountUnavailableText = "العدد المتوقع للفروض غير متاح.";
    private const string WeightsUnavailableText = "لا تتوفر أوزان المادة، لذلك لا يُحسب معدل المادة.";
    private const string LevelUnspecifiedText = "المستوى غير محدد";
    private const string HistoricalSuffix = " (تاريخي)";

    private readonly IGradeStore _grades;
    private readonly IStudentRepository _students;
    private readonly ISectionStore _sections;
    private readonly IStageRuleSetStore _rules;
    private readonly IActorProvider _actor;
    private readonly IReferenceDataService? _referenceData;
    private readonly TimeProvider _clock;

    public ContinuousAssessmentMarksService(
        IGradeStore grades,
        IStudentRepository students,
        ISectionStore sections,
        IStageRuleSetStore rules,
        IActorProvider actor,
        IReferenceDataService? referenceData = null,
        TimeProvider? clock = null)
    {
        _grades = grades ?? throw new ArgumentNullException(nameof(grades));
        _students = students ?? throw new ArgumentNullException(nameof(students));
        _sections = sections ?? throw new ArgumentNullException(nameof(sections));
        _rules = rules ?? throw new ArgumentNullException(nameof(rules));
        _actor = actor ?? throw new ArgumentNullException(nameof(actor));
        _referenceData = referenceData;
        _clock = clock ?? TimeProvider.System;
    }

    [ReadOnlyOperation("Reads continuous-assessment marks for the session cycle without writing.")]
    public async Task<ContinuousAssessmentMarksCatalog> GetCatalogAsync(
        string schoolYear, string? sectionKey, CancellationToken ct = default)
    {
        (string year, string cycle) = Authorize(schoolYear, requestedCycle: null);
        IReadOnlyList<Section> sections = await _sections.ListActiveByYearAndCycleAsync(year, cycle, ct).ConfigureAwait(false);
        IReadOnlyList<Student> students = await _students.ListByYearAsync(year, cycle, ct).ConfigureAwait(false);
        List<ContinuousAssessmentFilterOption> sectionOptions = BuildSections(sections, students);
        Dictionary<string, ContinuousAssessmentFilterOption> subjects = await ReferenceSubjectsAsync(year, cycle, ct).ConfigureAwait(false);

        bool gradeReadFailed = false;
        string? selected = BlankToNull(sectionKey);
        if (selected is not null)
        {
            GradeRead read = await ReadGradesAsync(year, cycle, ct).ConfigureAwait(false);
            gradeReadFailed = read.Failed;
            if (!read.Failed)
            {
                AddHistoricalSubjects(subjects, sections, students, read.Rows, selected, cycle);
            }
        }

        return new ContinuousAssessmentMarksCatalog(
            year,
            cycle,
            sectionOptions,
            subjects.Values.OrderBy(option => option.Label, Arabic).ToArray(),
            gradeReadFailed);
    }

    [ReadOnlyOperation("Builds one read-only continuous-assessment mark sheet without writing.")]
    public async Task<ContinuousAssessmentMarksSheet> GetSheetAsync(
        ContinuousAssessmentMarksRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        (string year, string cycle) = Authorize(request.SchoolYear, request.RequestedCycleCode);
        string sectionKey = (request.SectionKey ?? string.Empty).Trim();
        string subjectKey = (request.SubjectKey ?? string.Empty).Trim();
        string semester = StudentGradeIdentity.NormalizeSemester(request.Semester);
        if (sectionKey.Length == 0 || subjectKey.Length == 0 || semester is not ("1" or "2")
            || SubjectCatalog.IsNonExamSubject(SubjectCodeFromKey(subjectKey)))
        {
            return EmptySheet(ChooseFilters);
        }

        IReadOnlyList<Section> sections = await _sections.ListActiveByYearAndCycleAsync(year, cycle, ct).ConfigureAwait(false);
        IReadOnlyList<Student> students = await _students.ListByYearAsync(year, cycle, ct).ConfigureAwait(false);
        var lookup = new SectionLookup(sections);
        string? canonicalSection = lookup.Resolve(sectionKey);
        if (canonicalSection is null)
        {
            return EmptySheet("تعذر تحديد القسم.");
        }

        List<Student> roster = students
            .Where(student => Same(lookup.Resolve(student.Section), canonicalSection))
            .OrderBy(student => student.FullName, Arabic)
            .ThenBy(student => student.Code, StringComparer.OrdinalIgnoreCase)
            .ToList();

        GradeRead read = await ReadGradesAsync(year, cycle, ct).ConfigureAwait(false);
        if (read.Failed)
        {
            return EmptySheet(GradeReadFailedText, readFailed: true);
        }

        (string? levelCode, string? streamCode, bool levelUnspecified) =
            ResolveLevel(cycle, canonicalSection, lookup.Registered(canonicalSection), roster);
        string? branch = streamCode ?? BranchDetection.DetectBranch(canonicalSection);
        CalculationReferenceDateSelection? selection = CalculationReferenceDate.Resolve(year, explicitDate: null, _clock);
        RuleSetPayload? rules = selection is { } selected
            ? await _rules.GetForCalculationAsync(year, cycle, selected.Date, ct).ConfigureAwait(false)
            : null;
        bool rulesAvailable = rules is { HasActiveSet: true };
        string? subjectCode = SubjectCodeFromKey(subjectKey);
        string displaySubject = SubjectCatalog.GetLabel(subjectCode) ?? DisplayFromKey(subjectKey);
        var context = new GradingContextInput
        {
            SchoolYear = year,
            CycleCode = cycle,
            Section = canonicalSection,
            ClassName = canonicalSection,
            LevelCode = levelCode,
            StreamCode = streamCode,
            SubjectCode = subjectCode,
            Subject = displaySubject,
            RuleSet = rules,
        };
        ExamCountResolution examCount = StageRuleResolver.ResolveExamCount(displaySubject, branch, context);
        bool expectedCountAvailable = rulesAvailable && examCount.Ok
            && examCount.ExamCount is >= StageRuleEditing.MinExamCount and <= StageRuleEditing.MaxExamCount;

        HashSet<string> rosterCodes = new(roster.Select(student => student.Code), StringComparer.OrdinalIgnoreCase);
        List<ContinuousAssessmentMarkAssessment.ResolvedMark> marks = [];
        for (int index = 0; index < read.Rows.Count; index++)
        {
            GradeRecord grade = read.Rows[index];
            if (!rosterCodes.Contains(grade.StudentCode) || !IsCandidate(grade, cycle)
                || StudentGradeIdentity.NormalizeSemester(grade.Semester) != semester)
            {
                continue;
            }

            ContinuousAssessmentMarkAssessment.ResolvedMark mark = ContinuousAssessmentMarkAssessment.Resolve(grade, index);
            if (ContinuousAssessmentMarkAssessment.SubjectMatches(mark, subjectKey))
            {
                marks.Add(mark);
            }
        }

        var winnersByStudent = new Dictionary<string, Dictionary<string, ContinuousAssessmentMarkAssessment.ResolvedMark>>(StringComparer.OrdinalIgnoreCase);
        foreach (IGrouping<string, ContinuousAssessmentMarkAssessment.ResolvedMark> studentMarks in marks
            .GroupBy(mark => mark.Grade.StudentCode, StringComparer.OrdinalIgnoreCase))
        {
            if (studentMarks.Count() == 1)
            {
                ContinuousAssessmentMarkAssessment.ResolvedMark onlyMark = studentMarks.First();
                if (onlyMark.Code is null && !onlyMark.ExplicitUnknown && !onlyMark.UnrecognizedSuffix)
                {
                    onlyMark.Code = "EXAM_1";
                }
            }

            var winners = new Dictionary<string, ContinuousAssessmentMarkAssessment.ResolvedMark>(StringComparer.Ordinal);
            foreach (ContinuousAssessmentMarkAssessment.ResolvedMark mark in studentMarks)
            {
                string columnKey = mark.ColumnKey;
                if (!winners.TryGetValue(columnKey, out ContinuousAssessmentMarkAssessment.ResolvedMark? current)
                    || StudentGradeIdentity.IsPreferred(mark.Grade, mark.Position, current.Grade, current.Position))
                {
                    winners[columnKey] = mark;
                }
            }

            winnersByStudent[studentMarks.Key] = winners;
        }

        List<ContinuousAssessmentColumn> columns = BuildColumns(
            winnersByStudent.Values.SelectMany(row => row.Values),
            expectedCountAvailable ? examCount.ExamCount : 0);
        bool weightsMissing = false;
        int semesterNumber = int.Parse(semester, CultureInfo.InvariantCulture);
        var rows = new List<ContinuousAssessmentMarksRow>(roster.Count);
        foreach (Student student in roster)
        {
            winnersByStudent.TryGetValue(student.Code, out var winners);
            var cells = new List<ContinuousAssessmentCell>(columns.Count);
            foreach (ContinuousAssessmentColumn column in columns)
            {
                cells.Add(ToCell(column.Key, winners?.GetValueOrDefault(column.Key), cycle));
            }

            (string averageText, double? average, ContinuousAssessmentCellKind averageKind, bool gap) =
                SubjectAverage(winners is null ? [] : winners.Values, semesterNumber, branch, context, cycle);
            weightsMissing |= gap;
            rows.Add(new ContinuousAssessmentMarksRow(
                student.Code,
                student.FullName,
                cells,
                averageText,
                average,
                averageKind));
        }

        string status = BuildStatus(selection, rulesAvailable, expectedCountAvailable, weightsMissing, levelUnspecified);
        return new ContinuousAssessmentMarksSheet(
            ReadFailed: false,
            StatusText: status,
            RulesAvailable: rulesAvailable,
            ExpectedExamCountAvailable: expectedCountAvailable,
            ReferenceDateIsDefault: selection is { IsExplicit: false },
            ReferenceDateText: selection?.DisplayText,
            LevelNotice: levelUnspecified ? LevelUnspecifiedText : null,
            Columns: columns,
            Rows: rows);
    }

    private (string Year, string Cycle) Authorize(string? schoolYear, string? requestedCycle)
    {
        ActorContext actor = _actor.Current;
        AccessPolicy.Require(actor, Capability.PageView(ContinuousAssessmentMarksPage.Id));
        string cycle = AccessPolicy.RequireCycle(actor);
        if (!string.IsNullOrWhiteSpace(requestedCycle)
            && !string.Equals(requestedCycle.Trim(), cycle, StringComparison.Ordinal))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.Forbidden, string.Empty);
        }

        return (StudentValidation.RequireSchoolYear(schoolYear), cycle);
    }

    private async Task<GradeRead> ReadGradesAsync(string year, string cycle, CancellationToken ct)
    {
        GradePage page = await _grades.ListScopedAsync(year, cycle, section: null, ct).ConfigureAwait(false);
        return page.Total < 0 || page.Rows.Count != page.Total
            ? new GradeRead(true, [])
            : new GradeRead(false, page.Rows);
    }

    private async Task<Dictionary<string, ContinuousAssessmentFilterOption>> ReferenceSubjectsAsync(
        string year, string cycle, CancellationToken ct)
    {
        var subjects = new Dictionary<string, ContinuousAssessmentFilterOption>(StringComparer.OrdinalIgnoreCase);
        DateOnly? reference = CalculationReferenceDate.ResolveDate(year, clock: _clock);
        RuleSetPayload? rules = reference is { } date
            ? await _rules.GetForCalculationAsync(year, cycle, date, ct).ConfigureAwait(false)
            : null;
        var cycleSubjects = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (rules is { HasActiveSet: true })
        {
            IEnumerable<string?> codes = rules.Coefficients.Where(row => row.CycleCode == cycle).Select(row => row.SubjectCode)
                .Concat(rules.ExamCounts.Where(row => row.CycleCode == cycle).Select(row => row.SubjectCode))
                .Concat(rules.Weights.Where(row => row.CycleCode == cycle).Select(row => row.SubjectCode));
            cycleSubjects.UnionWith(codes.OfType<string>().Where(code => !string.IsNullOrWhiteSpace(code)));
        }

        if (_referenceData is not null)
        {
            ReferenceDataCatalogs catalogs = await _referenceData.GetCatalogsAsync(cycle, ct).ConfigureAwait(false);
            foreach (ReferenceDataSubjectOption subject in catalogs.Subjects)
            {
                if (cycleSubjects.Count == 0 || cycleSubjects.Contains(subject.Code))
                {
                    AddReferenceSubject(subjects, subject.Code, subject.Label);
                }
            }
        }
        else
        {
            foreach ((string code, string label) in SubjectCatalog.CodeToLabel)
            {
                if (cycleSubjects.Count == 0 || cycleSubjects.Contains(code))
                {
                    AddReferenceSubject(subjects, code, label);
                }
            }
        }

        foreach (string code in cycleSubjects.Where(code => !subjects.ContainsKey(code)))
        {
            AddReferenceSubject(subjects, code, SubjectCatalog.GetLabel(code));
        }

        return subjects;
    }

    private static void AddHistoricalSubjects(
        Dictionary<string, ContinuousAssessmentFilterOption> subjects,
        IReadOnlyList<Section> sections,
        IReadOnlyList<Student> students,
        IReadOnlyList<GradeRecord> grades,
        string sectionKey,
        string cycle)
    {
        var lookup = new SectionLookup(sections);
        string? canonicalSection = lookup.Resolve(sectionKey);
        if (canonicalSection is null)
        {
            return;
        }

        HashSet<string> codes = new(
            students.Where(student => Same(lookup.Resolve(student.Section), canonicalSection)).Select(student => student.Code),
            StringComparer.OrdinalIgnoreCase);
        foreach (GradeRecord grade in grades)
        {
            if (!codes.Contains(grade.StudentCode) || !IsCandidate(grade, cycle))
            {
                continue;
            }

            ContinuousAssessmentMarkAssessment.ResolvedMark mark = ContinuousAssessmentMarkAssessment.Resolve(grade, position: 0);
            string? code = mark.SubjectCode;
            if (SubjectCatalog.IsNonExamSubject(code))
            {
                continue;
            }

            if (code is not null)
            {
                if (!subjects.ContainsKey(code))
                {
                    subjects[code] = new ContinuousAssessmentFilterOption(code, (SubjectCatalog.GetLabel(code) ?? code) + HistoricalSuffix);
                }

                continue;
            }

            if (string.IsNullOrWhiteSpace(grade.Subject))
            {
                continue;
            }

            subjects.TryAdd(mark.SubjectKey, new ContinuousAssessmentFilterOption(mark.SubjectKey, mark.DisplaySubject + HistoricalSuffix));
        }
    }

    private static void AddReferenceSubject(
        Dictionary<string, ContinuousAssessmentFilterOption> subjects, string? code, string? label)
    {
        string cleanCode = (code ?? string.Empty).Trim();
        string cleanLabel = (label ?? string.Empty).Trim();
        string? resolved = cleanCode.Length > 0
            ? cleanCode.ToUpperInvariant()
            : SubjectCatalog.ResolveCode(cleanLabel);
        if (SubjectCatalog.IsNonExamSubject(resolved ?? cleanLabel))
        {
            return;
        }

        if (resolved is null)
        {
            if (cleanLabel.Length == 0)
            {
                return;
            }

            string key = "LEGACY:" + cleanLabel;
            subjects.TryAdd(key, new ContinuousAssessmentFilterOption(key, cleanLabel + HistoricalSuffix));
            return;
        }

        subjects[resolved] = new ContinuousAssessmentFilterOption(
            resolved,
            cleanLabel.Length > 0 ? cleanLabel : SubjectCatalog.GetLabel(resolved) ?? resolved);
    }

    private static List<ContinuousAssessmentFilterOption> BuildSections(
        IReadOnlyList<Section> sections, IReadOnlyList<Student> students)
    {
        var options = new Dictionary<string, ContinuousAssessmentFilterOption>(StringComparer.OrdinalIgnoreCase);
        foreach (Section section in sections)
        {
            string code = section.SectionCode.Trim();
            if (code.Length == 0 || options.ContainsKey(code))
            {
                continue;
            }

            string label = string.IsNullOrWhiteSpace(section.RawName) ? code : section.RawName.Trim();
            options[code] = new ContinuousAssessmentFilterOption(code, label);
        }

        foreach (Student student in students)
        {
            string section = (student.Section ?? string.Empty).Trim();
            if (section.Length == 0 || options.Keys.Any(key => Same(key, section))
                || sections.Any(row => Same(row.RawName, section) || Same(row.SectionCode, section)))
            {
                continue;
            }

            options[section] = new ContinuousAssessmentFilterOption(section, section);
        }

        return options.Values.OrderBy(option => option.Label, Arabic).ToList();
    }

    private static List<ContinuousAssessmentColumn> BuildColumns(
        IEnumerable<ContinuousAssessmentMarkAssessment.ResolvedMark> winners, int expectedExamCount)
    {
        var columns = new Dictionary<string, ContinuousAssessmentColumn>(StringComparer.Ordinal);
        if (expectedExamCount > 0)
        {
            for (int number = 1; number <= expectedExamCount; number++)
            {
                string code = "EXAM_" + number.ToString(CultureInfo.InvariantCulture);
                columns[code] = new ContinuousAssessmentColumn(code, ContinuousAssessmentMarkAssessment.HeaderFor(code));
            }
        }

        foreach (ContinuousAssessmentMarkAssessment.ResolvedMark winner in winners)
        {
            columns.TryAdd(winner.ColumnKey, new ContinuousAssessmentColumn(winner.ColumnKey, winner.Header));
        }

        return columns.Values
            .OrderBy(column => ContinuousAssessmentMarkAssessment.Family(column.Key))
            .ThenBy(column => ContinuousAssessmentMarkAssessment.TryExamNumber(column.Key, out int number) ? number : int.MaxValue)
            .ThenBy(column => column.Header, StringComparer.Ordinal)
            .ThenBy(column => column.Key, StringComparer.Ordinal)
            .ToList();
    }

    private static (string Text, double? Value, ContinuousAssessmentCellKind Kind, bool WeightsMissing) SubjectAverage(
        IEnumerable<ContinuousAssessmentMarkAssessment.ResolvedMark> winners,
        int semester,
        string? branch,
        GradingContextInput context,
        string cycle)
    {
        List<GradeRecord> entered = [];
        bool examSide = false;
        bool activitySide = false;
        foreach (ContinuousAssessmentMarkAssessment.ResolvedMark winner in winners)
        {
            if (!IsEnteredMark(winner.Grade, cycle))
            {
                continue;
            }

            if (winner.Code == ContinuousAssessmentMarkAssessment.Activities)
            {
                activitySide = true;
            }
            else
            {
                examSide = true;
            }

            entered.Add(new GradeRecord
            {
                StudentCode = winner.Grade.StudentCode,
                Subject = winner.DisplaySubject,
                SubjectCode = winner.SubjectCode,
                Assessment = winner.ColumnKey,
                Grade = winner.Grade.Grade,
                Semester = winner.Semester,
                SchoolYear = winner.Grade.SchoolYear,
                CycleCode = winner.Grade.CycleCode,
            });
        }

        TermSubjectAverages averages = StudentAverages.ComputeTermSubjectAverages(entered, semester, branch, context);
        bool weightsMissing = examSide && activitySide && averages.Incomplete;
        if (averages.Values.Count == 0)
        {
            return (GradeValues.AveragePlaceholder, null, ContinuousAssessmentCellKind.Empty, weightsMissing);
        }

        double value = averages.Values.Values.First();
        string text = GradeValues.FormatResultAverage(value, cycle);
        if (text == GradeValues.AveragePlaceholder)
        {
            return (text, null, ContinuousAssessmentCellKind.Empty, weightsMissing);
        }

        return (text, GradeValues.Round2(value), ContinuousAssessmentCellKind.Mark, weightsMissing);
    }

    private static ContinuousAssessmentCell ToCell(
        string columnKey, ContinuousAssessmentMarkAssessment.ResolvedMark? winner, string cycle)
    {
        if (winner is null)
        {
            return new ContinuousAssessmentCell(columnKey, ContinuousAssessmentCellKind.Empty, null, GradeValues.AveragePlaceholder);
        }

        if (!IsEnteredMark(winner.Grade, cycle))
        {
            return new ContinuousAssessmentCell(
                columnKey,
                ContinuousAssessmentCellKind.JustifiedAbsence,
                null,
                "غياب مبرر");
        }

        double? mark = winner.Grade.Grade;
        return new ContinuousAssessmentCell(
            columnKey,
            ContinuousAssessmentCellKind.Mark,
            mark,
            GradeValues.FormatResultAverage(mark, cycle));
    }

    private static string BuildStatus(
        CalculationReferenceDateSelection? selection,
        bool rulesAvailable,
        bool expectedCountAvailable,
        bool weightsMissing,
        bool levelUnspecified)
    {
        var parts = new List<string>();
        if (selection is not null)
        {
            parts.Add(selection.DisplayText);
        }

        if (!rulesAvailable)
        {
            parts.Add(RulesUnavailableText);
        }
        else if (!expectedCountAvailable)
        {
            parts.Add(ExamCountUnavailableText);
        }

        if (weightsMissing)
        {
            parts.Add(WeightsUnavailableText);
        }

        if (levelUnspecified)
        {
            parts.Add(LevelUnspecifiedText);
        }

        return string.Join(" ", parts);
    }

    private static (string? Level, string? Stream, bool Unspecified) ResolveLevel(
        string cycle, string sectionKey, IReadOnlyList<Section> matched, IReadOnlyList<Student> roster)
    {
        string[] sectionLevels = matched
            .Select(section => (section.LevelCode ?? string.Empty).Trim())
            .Where(level => level.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        string[] studentLevels = roster
            .Select(student => (student.Level ?? string.Empty).Trim())
            .Where(level => level.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        string[] streams = matched
            .Select(section => (section.StreamCode ?? string.Empty).Trim())
            .Where(stream => stream.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        string? stream = streams.Length == 1 ? streams[0] : null;
        bool primary = cycle == CycleCodes.Primary;
        if (sectionLevels.Length > 1)
        {
            return (null, stream, primary);
        }

        if (sectionLevels.Length == 1)
        {
            return (sectionLevels[0], stream, false);
        }

        if (primary)
        {
            return studentLevels.Length == 1 ? (studentLevels[0], stream, false) : (null, stream, true);
        }

        if (string.Equals(cycle, CycleCodes.Collegial, StringComparison.Ordinal))
        {
            string? inferred = CollegialLevels.MatchFromSection(sectionKey).Code;
            if (!string.IsNullOrWhiteSpace(inferred))
            {
                return (inferred, stream ?? "*", false);
            }
        }
        else if (string.Equals(cycle, CycleCodes.Qualifiant, StringComparison.Ordinal))
        {
            string? inferred = BranchDetection.InferQualifiantLevel(stream ?? BranchDetection.DetectBranch(sectionKey)).Code;
            if (!string.IsNullOrWhiteSpace(inferred))
            {
                return (inferred, stream, false);
            }
        }

        return studentLevels.Length == 1 ? (studentLevels[0], stream, false) : (null, stream, false);
    }

    private static bool IsCandidate(GradeRecord grade, string cycle) =>
        !ClassResultsCalculationService.IsExcludedUnifiedExamGrade(grade)
        && (IsEnteredMark(grade, cycle) || IsJustifiedAbsence(grade));

    private static bool IsEnteredMark(GradeRecord grade, string cycle) =>
        grade.Grade is { } mark && GradeValues.IsInRange(mark, cycle);

    private static bool IsJustifiedAbsence(GradeRecord grade) =>
        string.Equals(grade.Absence?.Trim(), GradeValues.JustifiedAbsence, StringComparison.OrdinalIgnoreCase);

    private static bool Same(string? left, string? right) =>
        string.Equals((left ?? string.Empty).Trim(), (right ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase);

    private static string? SubjectCodeFromKey(string subjectKey) =>
        subjectKey.StartsWith("LEGACY:", StringComparison.OrdinalIgnoreCase)
            ? null
            : subjectKey.ToUpperInvariant();

    private static string DisplayFromKey(string subjectKey) =>
        subjectKey.StartsWith("LEGACY:", StringComparison.OrdinalIgnoreCase)
            ? subjectKey["LEGACY:".Length..]
            : subjectKey;

    private static string? BlankToNull(string? value)
    {
        string trimmed = (value ?? string.Empty).Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }

    private static ContinuousAssessmentMarksSheet EmptySheet(string status, bool readFailed = false) =>
        new(
            readFailed,
            status,
            RulesAvailable: false,
            ExpectedExamCountAvailable: false,
            ReferenceDateIsDefault: false,
            ReferenceDateText: null,
            LevelNotice: null,
            Columns: [],
            Rows: []);

    private readonly record struct GradeRead(bool Failed, IReadOnlyList<GradeRecord> Rows);

    private sealed class SectionLookup(IReadOnlyList<Section> sections)
    {
        private readonly ILookup<string, Section> _byCode =
            sections.ToLookup(section => section.SectionCode.Trim(), StringComparer.OrdinalIgnoreCase);
        private readonly ILookup<string, string> _aliases = sections
            .Where(section => !string.IsNullOrWhiteSpace(section.RawName))
            .ToLookup(section => section.RawName!.Trim(), section => section.SectionCode.Trim(), StringComparer.OrdinalIgnoreCase);

        public string? Resolve(string? value)
        {
            string? key = BlankToNull(value);
            if (key is null || _byCode.Contains(key) || !_aliases.Contains(key))
            {
                return key;
            }

            string[] codes = _aliases[key].Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
            return codes.Length == 1 ? codes[0] : null;
        }

        public Section[] Registered(string key) => _byCode[key].ToArray();
    }
}
