using System.Globalization;
using Pencil2.Application.Auth;
using Pencil2.Application.Grading;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.StageRules;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;

namespace Pencil2.Application.Grades;

public sealed class MassarAverageComparisonService : IMassarAverageComparisonService
{
    private static readonly StringComparer ArabicComparer =
        StringComparer.Create(CultureInfo.GetCultureInfo("ar-MA"), ignoreCase: true);

    private readonly IMassarAverageWorkbookReader _reader;
    private readonly IGradeGroupedResultsQuery _results;
    private readonly IActorProvider _actor;

    public MassarAverageComparisonService(
        IMassarAverageWorkbookReader reader,
        IGradeGroupedResultsQuery results,
        IActorProvider actor)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(results);
        ArgumentNullException.ThrowIfNull(actor);
        _reader = reader;
        _results = results;
        _actor = actor;
    }

    [ReadOnlyOperation("Compares Massar MoyenneCc workbook averages with calculated application results without modifying records.")]
    public async Task<MassarAverageComparisonReport> CompareAsync(
        MassarAverageComparisonRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();

        // Authorization, scope validation, and the collegial-only phase-one gate
        // all run before any file or grade read.
        string cycleCode = AuthorizeCycle(request.CycleCode);
        string schoolYear = RequireSchoolYear(request.SchoolYear);
        string path = RequirePath(request.Path);

        MassarAverageWorkbook workbook =
            await _reader.ReadAsync(path, ct).ConfigureAwait(false);
        ValidateWorkbookScope(workbook, schoolYear, cycleCode);
        ct.ThrowIfCancellationRequested();

        // One opt-in, unfiltered (full data year + cycle) calculation carrying the
        // caller-supplied reference date through to the shared results path.
        var query = new ClassResultsQuery(
            SchoolYear: schoolYear,
            CycleCode: cycleCode,
            ClassName: null,
            ReferenceDate: request.ReferenceDate,
            ReferenceDateText: request.ReferenceDateText)
        {
            IncludeAssessmentDetails = true,
        };
        ClassResultsOutput output = await _results
            .ComputeGradeGroupedResultsAsync(query, ct)
            .ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();

        if (output is null)
        {
            throw new MassarAverageWorkbookException("تعذر تحميل نتائج الحساب للمقارنة.");
        }

        if (output.IsInvalidReferenceDate)
        {
            throw new MassarAverageWorkbookException("تاريخ المرجعية المحدد للمقارنة غير صالح.");
        }

        // Incomplete scoped reads fail closed with a safe error: no value in
        // the report may rest on a partial grade or roster load.
        if (output.GradeReadException is not null)
        {
            throw new MassarAverageWorkbookException("تعذر تحميل جميع النقط اللازمة للمقارنة.");
        }

        // StudentLookupException also reports grade rows whose student is absent
        // from the roster, so it cannot by itself mark the roster incomplete.
        // A populated roster stays membership-safe despite that report; a missing
        // roster, or an empty roster alongside a lookup failure, is incomplete.
        bool rosterAvailable = output.ComparisonRoster is not null
            && !(output.StudentLookupException is not null && output.ComparisonRoster.Count == 0);
        if (!rosterAvailable)
        {
            throw new MassarAverageWorkbookException("تعذر تحميل لائحة التلاميذ اللازمة للمقارنة.");
        }

        if (output.SectionLevelReadException is not null)
        {
            throw new MassarAverageWorkbookException("تعذر تحديد مستويات الأقسام اللازمة للمقارنة.");
        }

        var scope = new ScopeContext(
            Semester: workbook.Semester,
            RulesAvailable: output.RulesAvailable,
            SectionLevels: output.SectionLevels,
            SchoolYear: schoolYear,
            CycleCode: cycleCode,
            RuleSet: output.RuleSet);

        Dictionary<string, MassarComparisonRosterStudent> rosterByCode =
            ByStudentCode(output.ComparisonRoster, student => student.StudentCode);
        Dictionary<string, ComputedStudentResult> computedByCode =
            ByStudentCode(output.Rows, row => row.StudentCode);

        List<MassarAverageComparisonRow> rows = BuildRows(workbook, scope, rosterByCode, computedByCode, ct);

        return new MassarAverageComparisonReport(
            FileName: Path.GetFileName(path),
            SchoolYear: schoolYear,
            CycleCode: cycleCode,
            Semester: workbook.Semester,
            ReferenceDateLabel: output.ReferenceDateLabel,
            Rows: rows);
    }

    private string AuthorizeCycle(string? requestedCycleCode)
    {
        ActorContext actor = _actor.Current;
        AccessPolicy.Require(actor, Capability.PageView("grades-results"));
        string actorCycle = NormalizeCycle(AccessPolicy.RequireCycle(actor))!;
        string? requestCycle = NormalizeCycle(requestedCycleCode);
        if (requestCycle is null || !string.Equals(actorCycle, requestCycle, StringComparison.Ordinal))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.Forbidden, string.Empty);
        }

        if (!string.Equals(actorCycle, CycleCodes.Collegial, StringComparison.Ordinal))
        {
            throw new MassarAverageWorkbookException(
                "مقارنة معدلات مسار متاحة حالياً للسلك الثانوي الإعدادي فقط.");
        }

        return actorCycle;
    }

    private static string RequireSchoolYear(string? schoolYear) =>
        ImportNormalizer.NormalizeSchoolYear(schoolYear)
        ?? throw new MassarAverageWorkbookException("السنة الدراسية المطلوبة للمقارنة غير صالحة.");

    private static string RequirePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new MassarAverageWorkbookException("يرجى تحديد ملف مسار صالح للمقارنة.");
        }

        return path.Trim();
    }

    private static void ValidateWorkbookScope(
        MassarAverageWorkbook workbook,
        string expectedSchoolYear,
        string expectedCycleCode)
    {
        if (workbook is null)
        {
            throw new MassarAverageWorkbookException("تعذر قراءة محتوى ملف مسار.");
        }

        string? workbookYear = ImportNormalizer.NormalizeSchoolYear(workbook.SchoolYear);
        if (workbookYear is null || !string.Equals(workbookYear, expectedSchoolYear, StringComparison.Ordinal))
        {
            throw new MassarAverageWorkbookException(
                "السنة الدراسية في ملف مسار لا تطابق سنة البيانات المحددة.");
        }

        string? workbookCycle = NormalizeCycle(workbook.CycleCode);
        if (workbookCycle is null || !string.Equals(workbookCycle, expectedCycleCode, StringComparison.Ordinal))
        {
            throw new MassarAverageWorkbookException(
                "السلك التعليمي في ملف مسار لا يطابق السلك المحدد.");
        }

        if (workbook.Semester is not (1 or 2))
        {
            throw new MassarAverageWorkbookException("الدورة الدراسية في ملف مسار غير صالحة.");
        }

        if (workbook.Sheets is null || workbook.Sheets.Count == 0)
        {
            throw new MassarAverageWorkbookException(
                "لا يحتوي ملف مسار على أوراق أقسام صالحة للمقارنة.");
        }
    }

    private static Dictionary<string, T> ByStudentCode<T>(
        IEnumerable<T>? items,
        Func<T, string?> codeOf) where T : class
    {
        var map = new Dictionary<string, T>(StringComparer.OrdinalIgnoreCase);
        if (items is null)
        {
            return map;
        }

        foreach (T item in items)
        {
            if (item is null)
            {
                continue;
            }

            string code = ImportNormalizer.NormalizeStudentCode(codeOf(item));
            if (code.Length > 0)
            {
                map.TryAdd(code, item);
            }
        }

        return map;
    }

    private static List<MassarAverageComparisonRow> BuildRows(
        MassarAverageWorkbook workbook,
        ScopeContext scope,
        Dictionary<string, MassarComparisonRosterStudent> rosterByCode,
        Dictionary<string, ComputedStudentResult> computedByCode,
        CancellationToken ct)
    {
        var rows = new List<MassarAverageComparisonRow>();
        var workbookStudents = new HashSet<(string Section, string Code)>();
        var firstSheetBySection = new Dictionary<string, MassarAverageSheet>(StringComparer.OrdinalIgnoreCase);
        foreach (MassarAverageSheet sheet in workbook.Sheets)
        {
            firstSheetBySection.TryAdd(SectionKey(sheet.Section), sheet);
        }

        foreach (MassarAverageSheet sheet in workbook.Sheets)
        {
            string sectionKey = SectionKey(sheet.Section);
            IEnumerable<(MassarAverageReferenceRow Row, int Index)> orderedRows = sheet.Rows
                .Select((row, index) => (Row: row, Index: index))
                .OrderBy(item => item.Row.RowNumber)
                .ThenBy(item => item.Index);

            foreach ((MassarAverageReferenceRow referenceRow, _) in orderedRows)
            {
                ct.ThrowIfCancellationRequested();
                string code = ImportNormalizer.NormalizeStudentCode(referenceRow.StudentCode);
                workbookStudents.Add((sectionKey, code));
                rosterByCode.TryGetValue(code, out MassarComparisonRosterStudent? rosterStudent);
                ComputedStudentResult? computed = rosterStudent is not null
                    && SectionKey(rosterStudent.Section) == sectionKey
                    ? ComputedInSection(computedByCode, code, sectionKey)
                    : null;
                rows.Add(CompareStudent(scope, sheet, referenceRow, rosterStudent, computed, code));
            }
        }

        // App-only rows: roster pupils of a workbook section who are absent from
        // the file. They keep their application average and are emitted stably
        // after the file rows, grouped by workbook sheet order.
        var extrasBySection = new Dictionary<string, List<(string Code, MassarComparisonRosterStudent Student)>>(
            StringComparer.OrdinalIgnoreCase);
        foreach ((string code, MassarComparisonRosterStudent student) in rosterByCode)
        {
            string sectionKey = SectionKey(student.Section);
            if (sectionKey.Length == 0 || !firstSheetBySection.ContainsKey(sectionKey)
                || workbookStudents.Contains((sectionKey, code)))
            {
                continue;
            }

            if (!extrasBySection.TryGetValue(sectionKey, out List<(string Code, MassarComparisonRosterStudent Student)>? extras))
            {
                extras = [];
                extrasBySection[sectionKey] = extras;
            }

            extras.Add((code, student));
        }

        var emittedSections = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (MassarAverageSheet sheet in workbook.Sheets)
        {
            string sectionKey = SectionKey(sheet.Section);
            if (!emittedSections.Add(sectionKey)
                || !extrasBySection.TryGetValue(sectionKey, out List<(string Code, MassarComparisonRosterStudent Student)>? extras))
            {
                continue;
            }

            foreach ((string code, MassarComparisonRosterStudent student) in extras
                .OrderBy(item => NullIfWhiteSpace(item.Student.StudentName) ?? string.Empty, ArabicComparer)
                .ThenBy(item => item.Code, StringComparer.OrdinalIgnoreCase))
            {
                ct.ThrowIfCancellationRequested();
                ComputedStudentResult? computed = ComputedInSection(computedByCode, code, sectionKey);
                rows.Add(CompareStudent(scope, sheet, referenceRow: null, student, computed, code));
            }
        }

        return rows;
    }

    private static ComputedStudentResult? ComputedInSection(
        Dictionary<string, ComputedStudentResult> computedByCode, string code, string sectionKey) =>
        computedByCode.TryGetValue(code, out ComputedStudentResult? computed)
        && SectionKey(computed.Section) == sectionKey ? computed : null;

    private static MassarAverageComparisonRow CompareStudent(
        ScopeContext scope,
        MassarAverageSheet sheet,
        MassarAverageReferenceRow? referenceRow,
        MassarComparisonRosterStudent? rosterStudent,
        ComputedStudentResult? computedRow,
        string studentCode)
    {
        StudentAvailability availability = rosterStudent is null
            ? StudentAvailability.NotFound
            : StudentAvailability.Available;
        bool sectionMismatch = rosterStudent is not null
            && HasSectionOrLevelMismatch(scope, sheet, rosterStudent);

        ClassResultAssessmentDetails? details = computedRow?.AssessmentDetails;
        ClassResultTermDetails? term = details is null
            ? null
            : scope.Semester == 1 ? details.FirstTerm : details.SecondTerm;

        // Two-term semantics: only the workbook semester is read; a stored zero
        // is a real average, never a missing one.
        double? appAverage = RoundIfFinite(term?.Result.Value
            ?? (scope.Semester == 1 ? computedRow?.Term1Average : computedRow?.Term2Average));
        double? massarAverage = RoundIfFinite(referenceRow?.Average);

        List<ReferenceSubject> referenceSubjects = BuildReferenceSubjects(referenceRow?.SubjectAverages);
        bool termRuleError = HasTermRuleError(term, computedRow);
        List<MassarAverageSubjectComparison> subjects = BuildSubjectComparisons(
            scope, availability, sectionMismatch, referenceSubjects, term?.Subjects);

        double? reconstructed = null;
        if (scope.RulesAvailable && rosterStudent is not null && !sectionMismatch && referenceRow is not null)
        {
            string? branch = details?.Context.StreamCode ?? BranchDetection.DetectBranch(rosterStudent.Section);
            GradingContextInput context = details?.Context ?? new GradingContextInput
            {
                SchoolYear = scope.SchoolYear,
                CycleCode = scope.CycleCode,
                LevelCode = rosterStudent.LevelCode ?? sheet.LevelCode,
                Section = rosterStudent.Section,
                StreamCode = branch,
                RuleSet = scope.RuleSet,
            };
            reconstructed = ReconstructAverage(referenceSubjects, context, branch);
        }

        MassarAverageComparisonStatus status = DetermineStatus(
            scope, availability, sectionMismatch, hasReference: referenceRow is not null,
            appAverage, massarAverage, termRuleError, subjects);

        return new MassarAverageComparisonRow(
            StudentCode: studentCode,
            StudentName: FirstText(rosterStudent?.StudentName, referenceRow?.StudentName) ?? string.Empty,
            Section: NullIfWhiteSpace(sheet.Section) ?? string.Empty,
            LocalSection: NullIfWhiteSpace(rosterStudent?.Section),
            SourceSheet: referenceRow is null ? null : sheet.Name,
            SourceRow: referenceRow?.RowNumber,
            AppAverage: appAverage,
            MassarAverage: massarAverage,
            ReconstructedAverage: reconstructed,
            Status: status,
            Subjects: subjects);
    }

    private static bool HasSectionOrLevelMismatch(
        ScopeContext scope,
        MassarAverageSheet sheet,
        MassarComparisonRosterStudent rosterStudent)
    {
        string? localSection = NullIfWhiteSpace(rosterStudent.Section);
        if (localSection is null
            || !string.Equals(SectionKey(localSection), SectionKey(sheet.Section), StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string? sheetLevel = CanonicalLevel(sheet.LevelCode) ?? CanonicalLevelFromSection(sheet.Section);
        string? explicitLevel = CanonicalLevel(rosterStudent.LevelCode);
        string? mappedLevel = scope.SectionLevels is not null
            && scope.SectionLevels.TryGetValue(localSection, out string? mapped)
            ? CanonicalLevel(mapped)
            : null;
        string? inferredLevel = CanonicalLevelFromSection(localSection);

        if (explicitLevel is not null && mappedLevel is not null
            && !string.Equals(explicitLevel, mappedLevel, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (explicitLevel is not null && inferredLevel is not null
            && !string.Equals(explicitLevel, inferredLevel, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string? localLevel = explicitLevel ?? mappedLevel ?? inferredLevel;
        return sheetLevel is not null && localLevel is not null
            && !string.Equals(sheetLevel, localLevel, StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasTermRuleError(ClassResultTermDetails? term, ComputedStudentResult? computedRow)
    {
        if (term is not null)
        {
            return term.Result.Incomplete
                && (term.Result.Code is StageRuleErrorCodes.MissingRule or StageRuleErrorCodes.RulesUnavailable
                    || (term.Result.MissingCoefficients?.Count ?? 0) > 0);
        }

        return computedRow?.IsIncomplete == true
            && computedRow.Metadata?.Code is StageRuleErrorCodes.MissingRule or StageRuleErrorCodes.RulesUnavailable;
    }

    private static MassarAverageComparisonStatus DetermineStatus(
        ScopeContext scope,
        StudentAvailability availability,
        bool sectionMismatch,
        bool hasReference,
        double? appAverage,
        double? massarAverage,
        bool termRuleError,
        List<MassarAverageSubjectComparison> subjects)
    {
        if (availability == StudentAvailability.NotFound)
        {
            return MassarAverageComparisonStatus.StudentNotFound;
        }

        if (sectionMismatch)
        {
            return MassarAverageComparisonStatus.SectionMismatch;
        }

        if (!hasReference)
        {
            return MassarAverageComparisonStatus.MissingReference;
        }

        if (!scope.RulesAvailable || termRuleError || subjects.Any(subject =>
            subject.Status == MassarAverageComparisonStatus.MissingRule
            && (subject.MassarAverage is not null
                || subject.AppAverage is not null
                || (subject.Calculation?.Assessments?.Count ?? 0) > 0)))
        {
            return MassarAverageComparisonStatus.MissingRule;
        }

        if (massarAverage is null)
        {
            return MassarAverageComparisonStatus.MissingReference;
        }

        if (appAverage is null || subjects.Any(subject => subject.Status == MassarAverageComparisonStatus.MissingMarks))
        {
            return MassarAverageComparisonStatus.MissingMarks;
        }

        return AreEqualRounded(appAverage.Value, massarAverage.Value)
            && !subjects.Any(subject => subject.Status == MassarAverageComparisonStatus.Difference
                || subject.Status == MassarAverageComparisonStatus.MissingReference && subject.AppAverage is not null)
            ? MassarAverageComparisonStatus.Match
            : MassarAverageComparisonStatus.Difference;
    }

    private static List<ReferenceSubject> BuildReferenceSubjects(
        IReadOnlyDictionary<string, double?>? subjectAverages)
    {
        var entries = new List<ReferenceSubject>();
        if (subjectAverages is null || subjectAverages.Count == 0)
        {
            return entries;
        }

        foreach ((string rawKey, double? value) in subjectAverages)
        {
            entries.Add(new ReferenceSubject(ResolveSubjectIdentity(subjectCode: null, rawKey), value));
        }

        return entries;
    }

    private static List<MassarAverageSubjectComparison> BuildSubjectComparisons(
        ScopeContext scope,
        StudentAvailability availability,
        bool sectionMismatch,
        List<ReferenceSubject> referenceSubjects,
        IReadOnlyList<ClassResultSubjectDetails>? appSubjects)
    {
        var appByKey = new Dictionary<string, ClassResultSubjectDetails>(StringComparer.OrdinalIgnoreCase);
        var orderedAppSubjects = new List<(SubjectIdentity Identity, ClassResultSubjectDetails Details)>();
        if (appSubjects is not null)
        {
            foreach (ClassResultSubjectDetails appSubject in appSubjects)
            {
                if (appSubject is null)
                {
                    continue;
                }

                SubjectIdentity identity = ResolveSubjectIdentity(appSubject.SubjectCode, appSubject.Subject);
                if (appByKey.TryAdd(identity.Key, appSubject))
                {
                    orderedAppSubjects.Add((identity, appSubject));
                }
            }
        }

        var comparisons = new List<MassarAverageSubjectComparison>();
        var emittedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ReferenceSubject referenceSubject in referenceSubjects)
        {
            emittedKeys.Add(referenceSubject.Identity.Key);
            appByKey.TryGetValue(referenceSubject.Identity.Key, out ClassResultSubjectDetails? appSubject);
            comparisons.Add(CreateSubjectComparison(
                scope, availability, sectionMismatch,
                referenceSubject.Identity, referenceSubject.RawValue, appSubject));
        }

        foreach ((SubjectIdentity identity, ClassResultSubjectDetails appSubject) in orderedAppSubjects)
        {
            if (emittedKeys.Add(identity.Key))
            {
                comparisons.Add(CreateSubjectComparison(
                    scope, availability, sectionMismatch,
                    identity, rawMassarValue: null, appSubject));
            }
        }

        return comparisons;
    }

    private static MassarAverageSubjectComparison CreateSubjectComparison(
        ScopeContext scope,
        StudentAvailability availability,
        bool sectionMismatch,
        SubjectIdentity identity,
        double? rawMassarValue,
        ClassResultSubjectDetails? appSubject)
    {
        string? subjectCode = NullIfWhiteSpace(appSubject?.SubjectCode)?.ToUpperInvariant() ?? identity.Code;
        string subject = SubjectCatalog.GetLabel(subjectCode)
            ?? NullIfWhiteSpace(appSubject?.Subject)
            ?? NullIfWhiteSpace(identity.DisplaySubject)
            ?? subjectCode
            ?? string.Empty;
        double? appAverage = RoundIfFinite(appSubject?.Average);
        double? massarAverage = RoundIfFinite(rawMassarValue);

        MassarAverageComparisonStatus status;
        if (availability == StudentAvailability.NotFound)
        {
            status = MassarAverageComparisonStatus.StudentNotFound;
        }
        else if (sectionMismatch)
        {
            status = MassarAverageComparisonStatus.SectionMismatch;
        }
        else if (!scope.RulesAvailable || !string.IsNullOrWhiteSpace(appSubject?.RuleError)
            || (appSubject?.Coefficient is { Ok: false } && (appAverage is not null || massarAverage is not null)))
        {
            status = MassarAverageComparisonStatus.MissingRule;
        }
        else if (massarAverage is null)
        {
            status = MassarAverageComparisonStatus.MissingReference;
        }
        else if (appAverage is null)
        {
            status = MassarAverageComparisonStatus.MissingMarks;
        }
        else
        {
            status = AreEqualRounded(appAverage.Value, massarAverage.Value)
                ? MassarAverageComparisonStatus.Match
                : MassarAverageComparisonStatus.Difference;
        }

        return new MassarAverageSubjectComparison(
            SubjectCode: subjectCode,
            Subject: subject,
            AppAverage: appAverage,
            MassarAverage: massarAverage,
            Status: status,
            Calculation: appSubject);
    }

    private static double? ReconstructAverage(
        List<ReferenceSubject> referenceSubjects,
        GradingContextInput? studentContext,
        string? branch)
    {
        if (studentContext?.RuleSet is not { HasGradingRules: true })
        {
            return null;
        }

        var published = new List<(string Subject, double Avg)>();
        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ReferenceSubject referenceSubject in referenceSubjects)
        {
            if (referenceSubject.RawValue is not { } value || !double.IsFinite(value))
            {
                continue;
            }

            if (!seenKeys.Add(referenceSubject.Identity.Key))
            {
                return null;
            }

            published.Add((referenceSubject.Identity.DisplaySubject, value));
        }

        if (published.Count == 0)
        {
            return null;
        }

        TermAverageResult reconstruction = StudentAverages.ComputeWeightedGeneralAverage(published, branch, studentContext);
        return reconstruction.Ok ? RoundIfFinite(reconstruction.Value) : null;
    }

    private static SubjectIdentity ResolveSubjectIdentity(string? subjectCode, string? subjectName)
    {
        string? code = NullIfWhiteSpace(subjectCode)?.ToUpperInvariant();
        if (code is not null)
        {
            code = SubjectCatalog.ResolveCode(code) ?? MassarSubjectAliases.ResolveCode(code) ?? code;
        }
        else
        {
            string normalizedName = SubjectAveraging.NormalizeSubjectName(subjectName);
            code = SubjectCatalog.ResolveCode(normalizedName)
                ?? MassarSubjectAliases.ResolveCode(normalizedName)
                ?? SubjectCatalog.ResolveCode(subjectName)
                ?? MassarSubjectAliases.ResolveCode(subjectName);
        }

        if (code is not null)
        {
            string display = SubjectCatalog.GetLabel(code)
                ?? NullIfWhiteSpace(SubjectAveraging.NormalizeSubjectName(subjectName))
                ?? code;
            return new SubjectIdentity("CODE:" + code, code, display);
        }

        string fallbackDisplay = NullIfWhiteSpace(SubjectAveraging.NormalizeSubjectName(subjectName))
            ?? NullIfWhiteSpace(subjectName)
            ?? string.Empty;
        return new SubjectIdentity("NAME:" + LookupNormalizer.Normalize(fallbackDisplay), null, fallbackDisplay);
    }

    private static string? NormalizeCycle(string? cycleCode)
    {
        string? canonical = MassarStudentRosterPolicy.CanonicalizeCycle(cycleCode);
        if (canonical is not null)
        {
            return canonical;
        }

        string trimmed = ImportNormalizer.Text(cycleCode);
        return trimmed.Length == 0 ? null : trimmed.ToLowerInvariant();
    }

    private static string? CanonicalLevel(string? level)
    {
        string? trimmed = NullIfWhiteSpace(level);
        if (trimmed is null)
        {
            return null;
        }

        return EducationLevelStageResolver.Canonicalize(trimmed, CycleCodes.Collegial)
            ?? trimmed.ToUpperInvariant();
    }

    private static string? CanonicalLevelFromSection(string? section)
    {
        string? code = CollegialLevels.MatchFromSection(section).Code;
        return code is null ? null : CanonicalLevel(code);
    }

    private static string SectionKey(string? section) =>
        ImportNormalizer.NormalizeSectionCode(section);

    private static double? RoundIfFinite(double? value) =>
        value is { } number && double.IsFinite(number) ? GradeValues.Round2(number) : null;

    private static bool AreEqualRounded(double left, double right) =>
        Math.Abs(GradeValues.Round2(left) - GradeValues.Round2(right)) < 1e-9;

    private static string? FirstText(params string?[] values)
    {
        foreach (string? value in values)
        {
            string? trimmed = NullIfWhiteSpace(value);
            if (trimmed is not null)
            {
                return trimmed;
            }
        }

        return null;
    }

    private static string? NullIfWhiteSpace(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private enum StudentAvailability
    {
        Available,
        NotFound,
    }

    private sealed record ScopeContext(
        int Semester,
        bool RulesAvailable,
        IReadOnlyDictionary<string, string>? SectionLevels,
        string SchoolYear,
        string CycleCode,
        RuleSetPayload? RuleSet);

    private sealed record SubjectIdentity(string Key, string? Code, string DisplaySubject);

    private sealed record ReferenceSubject(SubjectIdentity Identity, double? RawValue);
}
