using System.Globalization;
using Pencil2.Application.Auth;
using Pencil2.Application.ImportCenter.Fet;
using Pencil2.Application.Staff;
using Pencil2.Application.StageRules;
using Pencil2.Application.Students;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Domain.Teachers;

namespace Pencil2.Application.Grades;

/// <summary>
/// Builds periodic grade worksheets (أوراق التنقيط الدورية) from the annual class
/// roster and active stage rules, without requiring existing grades.
/// Read-only operation: historical and closed data years remain readable/printable.
/// </summary>
public sealed class PeriodicGradeSheetService : IPeriodicGradeSheetQuery
{
    private static readonly StringComparer ArabicComparer =
        StringComparer.Create(CultureInfo.GetCultureInfo("ar-MA"), ignoreCase: true);

    private readonly IStudentRepository _students;
    private readonly ISectionStore _sections;
    private readonly IStageRuleSetStore _ruleStore;
    private readonly IActorProvider _actor;
    private readonly IPeriodicTeachingAssignmentReader? _assignments;
    private readonly ITeacherRepository? _teachers;
    private readonly IReferenceDataService? _referenceData;
    private readonly IStaffTimetableReader _timetable;
    private readonly TimeProvider _clock;

    public PeriodicGradeSheetService(
        IStudentRepository students,
        ISectionStore sections,
        IStageRuleSetStore ruleStore,
        IActorProvider actor,
        IPeriodicTeachingAssignmentReader? assignments = null,
        ITeacherRepository? teachers = null,
        IReferenceDataService? referenceData = null,
        TimeProvider? clock = null,
        IStaffTimetableReader? timetable = null)
    {
        _students = students ?? throw new ArgumentNullException(nameof(students));
        _sections = sections ?? throw new ArgumentNullException(nameof(sections));
        _ruleStore = ruleStore ?? throw new ArgumentNullException(nameof(ruleStore));
        _actor = actor ?? throw new ArgumentNullException(nameof(actor));
        _assignments = assignments;
        _teachers = teachers;
        _referenceData = referenceData;
        _clock = clock ?? TimeProvider.System;
        _timetable = timetable ?? NullStaffTimetableReader.Instance;
    }

    [ReadOnlyOperation("Loads periodic grade sheet options for the active cycle and data school year.")]
    public async Task<PeriodicGradeSheetOptions> LoadOptionsAsync(
        string schoolYear,
        CancellationToken ct = default)
    {
        string cycle = AuthorizeAndRequireCycle();
        string year = StudentValidation.RequireSchoolYear(schoolYear);

        IReadOnlyList<Section> activeSections =
            await _sections.ListActiveByYearAndCycleAsync(year, cycle, ct).ConfigureAwait(false);
        IReadOnlyList<Student> activeStudents =
            await _students.GetActiveCodesAsync(year, cycle, ct).ConfigureAwait(false);

        Dictionary<string, PeriodicSectionOption> sectionMap = new(StringComparer.OrdinalIgnoreCase);
        foreach (Section sec in activeSections)
        {
            string code = sec.SectionCode.Trim();
            if (code.Length == 0)
            {
                continue;
            }

            string label = string.IsNullOrWhiteSpace(sec.RawName) ? code : sec.RawName.Trim();
            (string? level, string? stream) = ResolveLevelAndStream(code, cycle, sec);
            sectionMap[code] = new PeriodicSectionOption(code, label, level, stream)
            {
                LevelLabel = ResolveLevelLabel(cycle, label, level),
            };
        }

        var registeredLabels = sectionMap.Values.Select(section => section.Label)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (Student student in activeStudents)
        {
            string code = (student.Section ?? string.Empty).Trim();
            if (code.Length == 0 || sectionMap.ContainsKey(code) || registeredLabels.Contains(code))
            {
                continue;
            }

            (string? level, string? stream) = ResolveLevelAndStream(code, cycle, sectionRow: null);
            level ??= TrimOrNull(student.Level);
            sectionMap[code] = new PeriodicSectionOption(code, code, level, stream)
            {
                LevelLabel = ResolveLevelLabel(cycle, code, level),
            };
        }

        Dictionary<string, PeriodicSubjectOption> subjectMap = new(StringComparer.OrdinalIgnoreCase);
        if (_referenceData is not null)
        {
            ReferenceDataCatalogs catalogs =
                await _referenceData.GetCatalogsAsync(cycle, ct).ConfigureAwait(false);
            foreach (ReferenceDataSubjectOption subject in catalogs.Subjects)
            {
                AddSubjectOption(subjectMap, subject.Code, subject.Label);
            }
        }
        else
        {
            foreach (var (code, label) in SubjectCatalog.CodeToLabel)
            {
                AddSubjectOption(subjectMap, code, label);
            }
        }

        IReadOnlyList<PeriodicTeachingAssignmentOption> assignments = _assignments is not null
            ? await _assignments.ListActiveByYearAndCycleAsync(year, cycle, ct).ConfigureAwait(false)
            : [];

        foreach (PeriodicTeachingAssignmentOption assignment in assignments)
        {
            string? resolvedCode = TrimOrNull(assignment.SubjectCode)
                ?? SubjectCatalog.ResolveCode(assignment.SubjectLabel);
            string resolvedLabel = TrimOrNull(assignment.SubjectLabel)
                ?? SubjectCatalog.GetLabel(resolvedCode)
                ?? resolvedCode
                ?? string.Empty;
            if (resolvedLabel.Length > 0)
            {
                AddSubjectOption(subjectMap, resolvedCode ?? resolvedLabel, resolvedLabel);
            }
        }

        List<PeriodicTeacherOption> teachers = [];
        if (_teachers is not null)
        {
            IReadOnlyList<Teacher> yearTeachers = _teachers.List(year, ct);
            foreach (Teacher teacher in yearTeachers
                .Where(t => t.DeletedAt is null && t.Active)
                .OrderBy(t => t.FullName, ArabicComparer)
                .ThenBy(t => t.Id))
            {
                teachers.Add(new PeriodicTeacherOption(
                    teacher.Id,
                    teacher.FullName.Trim(),
                    TrimOrNull(teacher.Ppr),
                    TrimOrNull(teacher.Subject)));
            }
        }

        var sections = sectionMap.Values.OrderBy(s => s.Label, ArabicComparer).ToList();
        var timetableOptions = await LoadTimetableOptionsAsync(year, cycle, sections, teachers, ct).ConfigureAwait(false);
        foreach (PeriodicTimetableOption lesson in timetableOptions)
        {
            if (lesson.SubjectCode is string subjectCode && !subjectMap.ContainsKey(subjectCode))
            {
                AddSubjectOption(subjectMap, subjectCode, SubjectCatalog.GetLabel(subjectCode) ?? subjectCode);
            }
        }

        return new PeriodicGradeSheetOptions(
            year,
            cycle,
            GetCycleLabel(cycle),
            sections,
            subjectMap.Values.OrderBy(s => s.Label, ArabicComparer).ToList(),
            teachers,
            assignments)
        {
            TimetableOptions = timetableOptions,
        };
    }

    private async Task<IReadOnlyList<PeriodicTimetableOption>> LoadTimetableOptionsAsync(
        string year,
        string cycle,
        List<PeriodicSectionOption> sections,
        List<PeriodicTeacherOption> teachers,
        CancellationToken ct)
    {
        if (sections.Count == 0 || teachers.Count == 0)
        {
            return [];
        }

        var sectionCodes = sections.ToDictionary(s => s.SectionCode, s => s.SectionCode, StringComparer.OrdinalIgnoreCase);
        foreach (PeriodicSectionOption section in sections)
        {
            sectionCodes.TryAdd(section.Label, section.SectionCode);
        }

        TeacherIdentity[] identities = teachers.Select(t => TeacherIdentity.Normalize(t.TeacherId, t.FullName)).ToArray();
        var lessonsByTeacher = await _timetable.GetTeachersLessonsBatchAsync(identities, year, cycle, ct).ConfigureAwait(false);
        HashSet<PeriodicTimetableOption> relevantLessons = [];
        foreach (var (teacher, lessons) in lessonsByTeacher)
        {
            if (teacher.Id is not int teacherId)
            {
                continue;
            }

            foreach (StaffLesson lesson in lessons)
            {
                if (sectionCodes.TryGetValue(SectionNameNormalizer.Normalize(lesson.Section), out string? sectionCode))
                {
                    relevantLessons.Add(new(teacherId, sectionCode, TimetableSubjectCode(lesson.Subject)));
                }
            }
        }

        return relevantLessons.ToArray();
    }

    private static string? TimetableSubjectCode(string? subject)
    {
        string? code = SubjectCatalog.ResolveCode(subject) ?? TrimOrNull(subject);
        return SubjectCatalog.IsNonExamSubject(code) ? null : code;
    }

    [ReadOnlyOperation("Suggests exam count from active stage rules without writing.")]
    public async Task<PeriodicExamCountSuggestion> SuggestExamCountAsync(
        string schoolYear,
        string section,
        string? subjectCodeOrLabel,
        CancellationToken ct = default)
    {
        string cycle = AuthorizeAndRequireCycle();
        string year = StudentValidation.RequireSchoolYear(schoolYear);
        string cleanSection = (section ?? string.Empty).Trim();
        string cleanSubject = (subjectCodeOrLabel ?? string.Empty).Trim();

        if (cleanSubject.Length == 0)
        {
            return new PeriodicExamCountSuggestion(
                false,
                null,
                null,
                null,
                "ورقة عامة فارغة: يرجى تحديد عدد الفروض صراحة.");
        }

        string? subjectCode = SubjectCatalog.ResolveCode(cleanSubject);
        if (SubjectCatalog.IsNonExamSubject(subjectCode ?? cleanSubject))
        {
            return new PeriodicExamCountSuggestion(
                false,
                null,
                null,
                StageRuleErrorCodes.MissingRule,
                "المادة المحددة لا تخضع لفروض المراقبة المستمرة الدورية؛ يرجى تحديد عدد الفروض يدويًا أو اختيار مادة أخرى.");
        }

        RuleSetPayload? ruleSet = await _ruleStore.GetActiveAsync(year, cycle, ct).ConfigureAwait(false);
        Section? sectionRow = await FindSectionAsync(year, cycle, cleanSection, ct).ConfigureAwait(false);
        (string? levelCode, string? streamCode) = ResolveLevelAndStream(cleanSection, cycle, sectionRow);

        string? branch = streamCode ?? BranchDetection.DetectBranch(cleanSection);
        var input = new GradingContextInput
        {
            SchoolYear = year,
            CycleCode = cycle,
            CycleLabel = GetCycleLabel(cycle),
            Section = cleanSection,
            ClassName = cleanSection,
            LevelCode = levelCode,
            StreamCode = streamCode,
            SubjectCode = subjectCode,
            Subject = cleanSubject,
            RuleSet = ruleSet,
        };

        ExamCountResolution resolution = StageRuleResolver.ResolveExamCount(cleanSubject, branch, input);
        if (!resolution.Ok)
        {
            string message = resolution.Error?.Message
                ?? StageRuleErrorCodes.GetMessage(resolution.Code)
                ?? "تعذر تحديد عدد الفروض تلقائيًا من قواعد السلك.";
            return new PeriodicExamCountSuggestion(false, null, null, resolution.Code, message);
        }

        return new PeriodicExamCountSuggestion(
            true,
            resolution.ExamCount,
            resolution.Source,
            null,
            null);
    }

    [ReadOnlyOperation("Builds read-only periodic grade sheet document data without writing.")]
    public async Task<PeriodicGradeSheetDocumentData> BuildSheetAsync(
        PeriodicGradeSheetRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        string cycle = AuthorizeAndRequireCycle();
        string year = StudentValidation.RequireSchoolYear(request.SchoolYear);

        if (!string.IsNullOrWhiteSpace(request.CycleCode)
            && !string.Equals(request.CycleCode.Trim(), cycle, StringComparison.Ordinal))
        {
            throw new BusinessRuleException(
                "السلك المحدد في الطلب لا يطابق سلك الجلسة الحالي.",
                "CYCLE_SCOPE_MISMATCH");
        }

        string section = (request.Section ?? string.Empty).Trim();
        if (section.Length == 0)
        {
            throw new BusinessRuleException("يرجى اختيار القسم أولاً.", "SECTION_REQUIRED");
        }

        string semester = NormalizeSemester(request.Semester);
        string semesterLabel = semester == PeriodicGradeSheetConstants.Semester1
            ? "الدورة الأولى"
            : "الدورة الثانية";

        string? subjectCode = TrimOrNull(request.SubjectCode);
        string? subjectLabel = TrimOrNull(request.SubjectLabel);
        if (subjectCode is null && subjectLabel is not null)
        {
            subjectCode = SubjectCatalog.ResolveCode(subjectLabel);
        }
        else if (subjectCode is not null && subjectLabel is null)
        {
            subjectLabel = SubjectCatalog.GetLabel(subjectCode) ?? subjectCode;
        }

        if (SubjectCatalog.IsNonExamSubject(subjectCode ?? subjectLabel))
        {
            throw new BusinessRuleException(
                "هذه المادة لا تخضع لأوراق تنقيط الفروض الدورية.",
                "NON_EXAM_SUBJECT");
        }

        string? teacherName = TrimOrNull(request.TeacherName);
        int? teacherId = request.TeacherId is > 0 ? request.TeacherId : null;
        if (teacherId is not null && teacherName is null && _teachers is not null)
        {
            Teacher? teacher = _teachers.Find(teacherId.Value, ct);
            if (teacher is not null && teacher.DeletedAt is null
                && string.Equals(teacher.SchoolYear, year, StringComparison.Ordinal))
            {
                teacherName = TrimOrNull(teacher.FullName);
            }
        }

        PeriodicExamCountSuggestion suggestion = await SuggestExamCountAsync(
            year, section, subjectLabel ?? subjectCode, ct).ConfigureAwait(false);

        int examCount;
        if (request.ExamCount is int requestedCount)
        {
            if (requestedCount < PeriodicGradeSheetConstants.MinExamCount
                || requestedCount > PeriodicGradeSheetConstants.MaxExamCount)
            {
                throw new BusinessRuleException(
                    $"عدد الفروض يجب أن يكون بين {PeriodicGradeSheetConstants.MinExamCount} و{PeriodicGradeSheetConstants.MaxExamCount}.",
                    "INVALID_EXAM_COUNT");
            }

            examCount = requestedCount;
        }
        else if (suggestion.HasRule && suggestion.SuggestedExamCount is int suggested)
        {
            examCount = Math.Clamp(
                suggested,
                PeriodicGradeSheetConstants.MinExamCount,
                PeriodicGradeSheetConstants.MaxExamCount);
        }
        else
        {
            throw new BusinessRuleException(
                "يرجى تحديد عدد الفروض صراحة في الورقة العامة أو عند غياب قاعدة المادة.",
                "EXAM_COUNT_REQUIRED");
        }

        Section? sectionRow = await FindSectionAsync(year, cycle, section, ct).ConfigureAwait(false);
        string? assignmentWarning = await ResolveAssignmentWarningAsync(
            year, cycle, section, sectionRow, subjectCode, subjectLabel, teacherId, teacherName, ct).ConfigureAwait(false);
        (string? levelCode, _) = ResolveLevelAndStream(section, cycle, sectionRow);
        string? levelLabel = ResolveLevelLabel(cycle, section, levelCode);

        IReadOnlyList<Student> yearStudents =
            await _students.GetActiveCodesAsync(year, cycle, ct).ConfigureAwait(false);

        List<PeriodicGradeSheetStudentRow> studentRows = yearStudents
            .Where(s => s.DeletedAt is null
                && s.Status == StudentStatus.Active
                && MatchesSection(s.Section, section, sectionRow))
            .OrderBy(s => (s.FullName ?? string.Empty).Trim(), ArabicComparer)
            .ThenBy(s => (s.Code ?? string.Empty).Trim(), StringComparer.Ordinal)
            .Select((s, index) => new PeriodicGradeSheetStudentRow(
                index + 1,
                (s.Code ?? string.Empty).Trim(),
                (s.FullName ?? string.Empty).Trim(),
                TrimOrNull(s.FamilyName),
                (s.Section ?? string.Empty).Trim()))
            .ToList();

        List<PeriodicGradeSheetColumn> columns = new(examCount + (request.IncludeIntegratedActivities ? 1 : 0));
        for (int i = 1; i <= examCount; i++)
        {
            columns.Add(new PeriodicGradeSheetColumn($"EXAM_{i}", $"الفرض {i}", IsActivityColumn: false));
        }

        if (request.IncludeIntegratedActivities)
        {
            columns.Add(new PeriodicGradeSheetColumn("ACTIVITIES", "الأنشطة المندمجة", IsActivityColumn: true));
        }

        bool isGeneralSheet = subjectLabel is null && teacherName is null;

        return new PeriodicGradeSheetDocumentData
        {
            SchoolYear = year,
            CycleCode = cycle,
            CycleLabel = GetCycleLabel(cycle),
            Section = string.IsNullOrWhiteSpace(sectionRow?.RawName) ? section : sectionRow.RawName.Trim(),
            LevelCode = levelCode,
            LevelLabel = levelLabel,
            SemesterCode = semester,
            SemesterLabel = semesterLabel,
            SubjectCode = subjectCode,
            SubjectLabel = subjectLabel,
            TeacherId = teacherId,
            TeacherName = teacherName,
            ExamCount = examCount,
            IncludeIntegratedActivities = request.IncludeIntegratedActivities,
            IncludeGuardianSignature = request.IncludeGuardianSignature,
            IsGeneralSheet = isGeneralSheet,
            ExamCountSuggestion = suggestion,
            AssignmentWarning = assignmentWarning,
            Columns = columns,
            Students = studentRows,
            GeneratedAt = _clock.GetLocalNow(),
        };
    }

    private string AuthorizeAndRequireCycle()
    {
        AccessPolicy.Require(_actor.Current, Capability.PageView(PeriodicGradeSheetConstants.PageId));
        return AccessPolicy.RequireCycle(_actor.Current);
    }

    private async Task<Section?> FindSectionAsync(
        string year,
        string cycle,
        string section,
        CancellationToken ct)
    {
        IReadOnlyList<Section> sections =
            await _sections.ListActiveByYearAndCycleAsync(year, cycle, ct).ConfigureAwait(false);
        return sections.FirstOrDefault(s =>
            string.Equals(s.SectionCode.Trim(), section, StringComparison.OrdinalIgnoreCase)
            || string.Equals(s.RawName.Trim(), section, StringComparison.OrdinalIgnoreCase));
    }

    private async Task<string?> ResolveAssignmentWarningAsync(
        string year,
        string cycle,
        string section,
        Section? sectionRow,
        string? subjectCode,
        string? subjectLabel,
        int? teacherId,
        string? teacherName,
        CancellationToken ct)
    {
        if (_assignments is null || (subjectCode is null && subjectLabel is null && teacherId is null && teacherName is null))
        {
            return null;
        }

        IReadOnlyList<PeriodicTeachingAssignmentOption> all =
            await _assignments.ListActiveByYearAndCycleAsync(year, cycle, ct).ConfigureAwait(false);
        List<PeriodicTeachingAssignmentOption> classAssignments = all
            .Where(a => MatchesSection(a.Section, section, sectionRow))
            .ToList();

        bool matched = classAssignments.Any(a =>
            MatchesSubject(a, subjectCode, subjectLabel)
            && MatchesTeacher(a, teacherId, teacherName));
        if (matched)
        {
            return null;
        }

        if (teacherId is not null || teacherName is not null)
        {
            var lessons = await _timetable.GetTeacherLessonsAsync(teacherId, teacherName ?? string.Empty, year, cycle, ct)
                .ConfigureAwait(false);
            if (lessons.Any(lesson => MatchesSection(SectionNameNormalizer.Normalize(lesson.Section), section, sectionRow)
                && (subjectCode is null || string.Equals(TimetableSubjectCode(lesson.Subject), subjectCode, StringComparison.OrdinalIgnoreCase))))
            {
                return null;
            }
        }

        if (classAssignments.Count == 0)
        {
            return "لا توجد تكليفات تدريسية مسجلة لهذا القسم في سنة البيانات؛ تبقى تهيئة الورقة متاحة.";
        }

        return "لا يوجد تكليف تدريسي مطابق للاختيار الحالي في هذا القسم؛ تحقّق من المادة أو الأستاذ أو واصل بصيغة ورقة عامة.";
    }

    private static bool MatchesSubject(
        PeriodicTeachingAssignmentOption assignment,
        string? subjectCode,
        string? subjectLabel)
    {
        if (subjectCode is null && subjectLabel is null)
        {
            return true;
        }

        if (subjectCode is not null
            && string.Equals(assignment.SubjectCode?.Trim(), subjectCode, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (subjectLabel is not null
            && string.Equals(assignment.SubjectLabel.Trim(), subjectLabel, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string? assignmentCode = SubjectCatalog.ResolveCode(assignment.SubjectLabel);
        return subjectCode is not null
            && assignmentCode is not null
            && string.Equals(assignmentCode, subjectCode, StringComparison.OrdinalIgnoreCase);
    }

    private static bool MatchesTeacher(
        PeriodicTeachingAssignmentOption assignment,
        int? teacherId,
        string? teacherName)
    {
        if (teacherId is null && teacherName is null)
        {
            return true;
        }

        if (teacherId is not null && assignment.TeacherId == teacherId.Value)
        {
            return true;
        }

        return teacherName is not null
            && string.Equals(assignment.TeacherName.Trim(), teacherName, StringComparison.OrdinalIgnoreCase);
    }

    private static bool MatchesSection(string? candidate, string requestedSection, Section? sectionRow)
    {
        string value = (candidate ?? string.Empty).Trim();
        if (value.Length == 0)
        {
            return false;
        }

        if (string.Equals(value, requestedSection, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (sectionRow is null)
        {
            return false;
        }

        return string.Equals(value, sectionRow.SectionCode.Trim(), StringComparison.OrdinalIgnoreCase)
            || (!string.IsNullOrWhiteSpace(sectionRow.RawName)
                && string.Equals(value, sectionRow.RawName.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    private static (string? LevelCode, string? StreamCode) ResolveLevelAndStream(
        string section,
        string cycle,
        Section? sectionRow)
    {
        string? levelCode = TrimOrNull(sectionRow?.LevelCode);
        string? streamCode = TrimOrNull(sectionRow?.StreamCode);

        if (string.Equals(cycle, CycleCodes.Collegial, StringComparison.Ordinal))
        {
            levelCode ??= CollegialLevels.MatchFromSection(section).Code;
            streamCode ??= "*";
        }
        else if (string.Equals(cycle, CycleCodes.Qualifiant, StringComparison.Ordinal))
        {
            string? branch = streamCode ?? BranchDetection.DetectBranch(section);
            streamCode ??= branch;
            levelCode ??= BranchDetection.InferQualifiantLevel(branch).Code;
        }

        return (levelCode, streamCode);
    }

    private static string? ResolveLevelLabel(string cycle, string section, string? levelCode)
    {
        if (string.Equals(cycle, CycleCodes.Collegial, StringComparison.Ordinal))
        {
            var matched = CollegialLevels.Levels.FirstOrDefault(
                l => string.Equals(l.Code, levelCode, StringComparison.OrdinalIgnoreCase));
            if (matched.Name is not null)
            {
                return matched.Name;
            }

            return CollegialLevels.MatchFromSection(section).Label ?? levelCode;
        }

        if (string.Equals(cycle, CycleCodes.Qualifiant, StringComparison.Ordinal))
        {
            string? branch = BranchDetection.DetectBranch(section);
            return BranchDetection.InferQualifiantLevel(levelCode).Label
                ?? BranchDetection.InferQualifiantLevel(branch).Label
                ?? levelCode;
        }

        return levelCode;
    }

    private static void AddSubjectOption(
        Dictionary<string, PeriodicSubjectOption> map,
        string code,
        string label)
    {
        string cleanCode = (code ?? string.Empty).Trim();
        string cleanLabel = (label ?? string.Empty).Trim();
        if (cleanCode.Length == 0 && cleanLabel.Length == 0)
        {
            return;
        }

        string effectiveCode = cleanCode.Length > 0 ? cleanCode : (SubjectCatalog.ResolveCode(cleanLabel) ?? cleanLabel);
        if (SubjectCatalog.IsNonExamSubject(effectiveCode))
        {
            return;
        }

        string effectiveLabel = cleanLabel.Length > 0
            ? cleanLabel
            : (SubjectCatalog.GetLabel(effectiveCode) ?? effectiveCode);

        map[effectiveCode] = new PeriodicSubjectOption(effectiveCode, effectiveLabel);
    }

    private static string NormalizeSemester(string? semester)
    {
        string trimmed = (semester ?? string.Empty).Trim();
        return trimmed switch
        {
            PeriodicGradeSheetConstants.Semester1 => PeriodicGradeSheetConstants.Semester1,
            PeriodicGradeSheetConstants.Semester2 => PeriodicGradeSheetConstants.Semester2,
            _ => throw new BusinessRuleException(
                "الدورة المحددة غير صالحة؛ يرجى اختيار الدورة الأولى أو الثانية.",
                "INVALID_SEMESTER"),
        };
    }

    private static string GetCycleLabel(string cycleCode) => cycleCode switch
    {
        CycleCodes.Collegial => "الثانوي الإعدادي",
        CycleCodes.Qualifiant => "الثانوي التأهيلي",
        CycleCodes.Primary => "الابتدائي",
        _ => cycleCode,
    };

    private static string? TrimOrNull(string? value)
    {
        string trimmed = (value ?? string.Empty).Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }
}
