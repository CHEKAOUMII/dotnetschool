using System.Data;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Pencil2.Application.Grading;
using Pencil2.Contracts;
using Pencil2.Domain.Grading;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Security;

namespace Pencil2.Server.Endpoints;

public static partial class AcademicFacadesEndpoints
{
    private static async Task<IResult> GetGradeSheetOverviewScopeAsync(
        HttpContext httpContext,
        string? schoolYear,
        ServerRequestContextAccessor requestContextAccessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        CancellationToken ct)
    {
        ServerRequestContext requestContext = EndpointRequestHelpers.RequireActiveContext(requestContextAccessor);
        ServerPageAccessGuard.RequirePageAccess(
            requestContext.Session.Role,
            "grades-sheets");

        string cycleCode = requestContext.ActiveCycleCode!.Trim();
        string? resolvedSchoolYear = ResolveSchoolYear(schoolYear, requestContext);
        if (string.IsNullOrWhiteSpace(resolvedSchoolYear))
        {
            return EndpointRequestHelpers.BadRequest(httpContext, "SCHOOL_YEAR_REQUIRED", "The schoolYear query parameter is required.");
        }

        await using Pencil2DbContext db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        IsolationLevel isolation = db.Database.IsNpgsql() ? IsolationLevel.RepeatableRead : IsolationLevel.Unspecified;
        await using IDbContextTransaction tx = isolation == IsolationLevel.Unspecified
            ? await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false)
            : await db.Database.BeginTransactionAsync(isolation, ct).ConfigureAwait(false);

        List<GradeSheetSectionOptionDto> sections = await LoadSectionsAsync(db, cycleCode, resolvedSchoolYear, ct)
            .ConfigureAwait(false);
        List<GradeSheetSubjectOptionDto> subjects = [];
        List<GradeSheetSemesterOptionDto> semesters = [];
        await LoadSubjectAndSemesterOptionsAsync(db, cycleCode, resolvedSchoolYear, subjects, semesters, ct)
            .ConfigureAwait(false);

        GradesSheetOverviewResponse? defaultSheet = null;
        if (sections.Count == 1 && semesters.Count > 0)
        {
            GradeSheetSemesterOptionDto semester = semesters
                .OrderByDescending(option => option.RecordedMarksCount)
                .ThenBy(option => option.Semester)
                .First();
            defaultSheet = await QueryGradeSheetAsync(
                db,
                cycleCode,
                resolvedSchoolYear,
                sections[0].Code,
                semester.Semester,
                subject: null,
                ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
        return Results.Ok(new GradeSheetOverviewScopeResponse(
            cycleCode,
            resolvedSchoolYear,
            sections,
            subjects,
            semesters,
            defaultSheet));
    }

    private static async Task<GradesSheetOverviewResponse> LoadGradeSheetAsync(
        IDbContextFactory<Pencil2DbContext> dbFactory,
        string cycleCode,
        string schoolYear,
        string section,
        int semester,
        string? subject,
        CancellationToken ct)
    {
        await using Pencil2DbContext db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        IsolationLevel isolation = db.Database.IsNpgsql() ? IsolationLevel.RepeatableRead : IsolationLevel.Unspecified;
        await using IDbContextTransaction tx = isolation == IsolationLevel.Unspecified
            ? await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false)
            : await db.Database.BeginTransactionAsync(isolation, ct).ConfigureAwait(false);

        GradesSheetOverviewResponse sheet = await QueryGradeSheetAsync(
            db, cycleCode, schoolYear, section, semester, subject, ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        return sheet;
    }

    private static async Task<GradesSheetOverviewResponse> QueryGradeSheetAsync(
        Pencil2DbContext db,
        string cycleCode,
        string schoolYear,
        string section,
        int semester,
        string? subject,
        CancellationToken ct)
    {
        string normalizedSection = section.Trim();
        string[] acceptedSemesterTokens = semester == 1
            ? ["1", "1.0", "S1", "s1"]
            : ["2", "2.0", "S2", "s2"];

        int totalStudents = await db.Students
            .AsNoTracking()
            .CountAsync(
                s => s.SchoolYear == schoolYear
                    && s.CycleCode == cycleCode
                    && s.ArchivedAt == null
                    && s.Section != null
                    && s.Section.Trim() == normalizedSection,
                ct)
            .ConfigureAwait(false);

        IQueryable<GradeRecord> gradesQuery = db.Grades
            .AsNoTracking()
            .Where(g => g.SchoolYear == schoolYear
                && g.CycleCode == cycleCode
                && g.Section != null
                && g.Section.Trim() == normalizedSection
                && g.Semester != null
                && acceptedSemesterTokens.Contains(g.Semester.Trim()));

        if (!string.IsNullOrWhiteSpace(subject))
        {
            gradesQuery = ApplySubjectFilter(gradesQuery, subject.Trim(), db.Database.IsNpgsql());
        }

        var rawRows = await (
            from grade in gradesQuery
            join student in db.Students.AsNoTracking()
                .Where(s => s.SchoolYear == schoolYear
                    && s.CycleCode == cycleCode
                    && s.ArchivedAt == null)
                on grade.StudentCode equals student.Code into studentGroup
            from student in studentGroup.DefaultIfEmpty()
            select new
            {
                StudentId = student != null ? (long)student.Id : (long)(grade.StudentId ?? 0),
                grade.StudentCode,
                StudentFullName = student != null ? student.FullName : string.Empty,
                grade.Subject,
                grade.SubjectCode,
                grade.Assessment,
                grade.Grade,
                grade.Absence,
            })
            .ToListAsync(ct)
            .ConfigureAwait(false);

        List<GradeSheetRowDto> rows = rawRows
            .Select(row =>
            {
                string subjectName = SubjectCatalog.GetLabel(row.SubjectCode)
                    ?? SubjectCatalog.GetLabel(row.Subject)
                    ?? row.Subject;
                string assessmentKey = !string.IsNullOrWhiteSpace(row.Assessment)
                    ? row.Assessment.Trim()
                    : (LegacyAssessmentSuffix.Parse(row.Subject) ?? string.Empty);
                bool isAbsent = !string.IsNullOrWhiteSpace(row.Absence);
                bool isJustifiedAbsence = string.Equals(
                    row.Absence?.Trim(),
                    GradeValues.JustifiedAbsence,
                    StringComparison.OrdinalIgnoreCase);

                return new GradeSheetRowDto(
                    row.StudentId,
                    row.StudentCode,
                    row.StudentFullName,
                    subjectName,
                    assessmentKey,
                    row.Grade,
                    isAbsent,
                    isJustifiedAbsence);
            })
            .OrderBy(r => r.StudentFullName, StringComparer.Ordinal)
            .ThenBy(r => r.StudentCode, StringComparer.Ordinal)
            .ThenBy(r => r.SubjectName, StringComparer.Ordinal)
            .ThenBy(r => r.AssessmentKey, StringComparer.Ordinal)
            .ToList();

        int recordedMarksCount = rows.Count(r => r.Score.HasValue);
        return new GradesSheetOverviewResponse(
            cycleCode,
            schoolYear,
            normalizedSection,
            semester,
            rows,
            totalStudents,
            recordedMarksCount);
    }

    private static async Task<List<GradeSheetSectionOptionDto>> LoadSectionsAsync(
        Pencil2DbContext db,
        string cycleCode,
        string schoolYear,
        CancellationToken ct)
    {
        var catalog = await db.Sections
            .AsNoTracking()
            .Where(s => s.SchoolYear == schoolYear && s.CycleCode == cycleCode && s.IsActive)
            .Select(s => new { s.SectionCode, s.RawName })
            .ToListAsync(ct)
            .ConfigureAwait(false);

        List<string?> studentSections = await db.Students
            .AsNoTracking()
            .Where(s => s.SchoolYear == schoolYear && s.CycleCode == cycleCode && s.ArchivedAt == null)
            .Select(s => s.Section)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        List<string?> gradeSections = await db.Grades
            .AsNoTracking()
            .Where(g => g.SchoolYear == schoolYear && g.CycleCode == cycleCode)
            .Select(g => g.Section)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        Dictionary<string, GradeSheetSectionBucket> sections = new(StringComparer.OrdinalIgnoreCase);
        foreach (var row in catalog)
        {
            string code = row.SectionCode.Trim();
            if (code.Length == 0)
            {
                continue;
            }

            sections[code] = new GradeSheetSectionBucket
            {
                Code = code,
                Label = string.IsNullOrWhiteSpace(row.RawName) ? code : row.RawName.Trim(),
            };
        }

        Dictionary<string, int> studentCounts = new(StringComparer.OrdinalIgnoreCase);
        foreach (string? section in studentSections)
        {
            if (string.IsNullOrWhiteSpace(section))
            {
                continue;
            }

            string code = section.Trim();
            studentCounts.TryGetValue(code, out int count);
            studentCounts[code] = count + 1;
            if (!sections.ContainsKey(code))
            {
                sections[code] = new GradeSheetSectionBucket { Code = code, Label = code };
            }
        }

        foreach (string? section in gradeSections)
        {
            if (string.IsNullOrWhiteSpace(section))
            {
                continue;
            }

            string code = section.Trim();
            if (!sections.ContainsKey(code))
            {
                sections[code] = new GradeSheetSectionBucket { Code = code, Label = code };
            }
        }

        foreach ((string code, GradeSheetSectionBucket bucket) in sections)
        {
            if (studentCounts.TryGetValue(code, out int count))
            {
                bucket.StudentCount = count;
            }
        }

        return sections.Values
            .OrderBy(section => section.Label, StringComparer.Ordinal)
            .ThenBy(section => section.Code, StringComparer.Ordinal)
            .Select(section => new GradeSheetSectionOptionDto(section.Code, section.Label, section.StudentCount))
            .ToList();
    }

    private static async Task LoadSubjectAndSemesterOptionsAsync(
        Pencil2DbContext db,
        string cycleCode,
        string schoolYear,
        List<GradeSheetSubjectOptionDto> subjects,
        List<GradeSheetSemesterOptionDto> semesters,
        CancellationToken ct)
    {
        var educationSubjects = await db.EducationSubjects
            .AsNoTracking()
            .Where(s => s.IsActive)
            .Select(s => new { s.SubjectCode, s.LabelAr })
            .ToListAsync(ct)
            .ConfigureAwait(false);
        Dictionary<string, string> educationLabels = new(StringComparer.OrdinalIgnoreCase);
        foreach (var subject in educationSubjects)
        {
            if (!string.IsNullOrWhiteSpace(subject.SubjectCode) && !string.IsNullOrWhiteSpace(subject.LabelAr))
            {
                educationLabels[subject.SubjectCode.Trim()] = subject.LabelAr.Trim();
            }
        }

        var facts = await db.Grades
            .AsNoTracking()
            .Where(g => g.SchoolYear == schoolYear && g.CycleCode == cycleCode)
            .Select(g => new
            {
                g.Subject,
                g.SubjectCode,
                g.Semester,
                HasScore = g.Grade != null,
            })
            .ToListAsync(ct)
            .ConfigureAwait(false);

        Dictionary<string, GradeSheetSubjectBucket> subjectBuckets = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<int, GradeSheetSemesterBucket> semesterBuckets = [];
        foreach (var fact in facts)
        {
            string rawSubject = fact.Subject.Trim();
            string? rawCode = string.IsNullOrWhiteSpace(fact.SubjectCode) ? null : fact.SubjectCode.Trim();
            string? canonical = SubjectCatalog.ResolveCode(rawCode)
                ?? SubjectCatalog.ResolveCode(rawSubject)
                ?? MassarSubjectAliases.ResolveCode(rawCode)
                ?? MassarSubjectAliases.ResolveCode(rawSubject);
            string key = canonical
                ?? rawCode
                ?? rawSubject;
            if (string.IsNullOrWhiteSpace(key))
            {
                continue;
            }

            if (!subjectBuckets.TryGetValue(key, out GradeSheetSubjectBucket? subjectBucket))
            {
                string label = LabelFor(educationLabels, key, rawSubject);
                subjectBucket = new GradeSheetSubjectBucket { Code = key, Label = label };
                subjectBuckets[key] = subjectBucket;
            }

            subjectBucket.RowCount++;
            if (fact.HasScore)
            {
                subjectBucket.RecordedMarksCount++;
            }

            int? semester = NormalizeSemester(fact.Semester);
            if (semester is not int semesterNumber)
            {
                continue;
            }

            if (!semesterBuckets.TryGetValue(semesterNumber, out GradeSheetSemesterBucket? semesterBucket))
            {
                semesterBucket = new GradeSheetSemesterBucket { Semester = semesterNumber };
                semesterBuckets[semesterNumber] = semesterBucket;
            }

            if (fact.HasScore)
            {
                semesterBucket.RecordedMarksCount++;
            }
        }

        subjects.AddRange(subjectBuckets.Values
            .Where(subject => subject.RowCount > 0)
            .OrderBy(subject => subject.Label, StringComparer.Ordinal)
            .ThenBy(subject => subject.Code, StringComparer.Ordinal)
            .Select(subject => new GradeSheetSubjectOptionDto(
                subject.Code,
                subject.Label,
                subject.RecordedMarksCount)));

        semesters.AddRange(semesterBuckets.Values
            .OrderBy(semester => semester.Semester)
            .Select(semester => new GradeSheetSemesterOptionDto(
                semester.Semester,
                SemesterLabel(semester.Semester),
                semester.RecordedMarksCount)));
    }

    private static string LabelFor(
        Dictionary<string, string> educationLabels,
        string key,
        string rawSubject)
    {
        if (educationLabels.TryGetValue(key, out string? fromCatalog) && !string.IsNullOrWhiteSpace(fromCatalog))
        {
            return fromCatalog;
        }

        return SubjectCatalog.GetLabel(key)
            ?? (string.IsNullOrWhiteSpace(rawSubject) ? key : rawSubject);
    }

    private static int? NormalizeSemester(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        string token = raw.Trim();
        if (token is "1" or "1.0" or "S1" or "s1")
        {
            return 1;
        }

        if (token is "2" or "2.0" or "S2" or "s2")
        {
            return 2;
        }

        return null;
    }

    private static string SemesterLabel(int semester) => semester switch
    {
        1 => "الدورة الأولى",
        2 => "الدورة الثانية",
        _ => string.Create(CultureInfo.InvariantCulture, $"الدورة {semester}"),
    };

    private sealed class GradeSheetSectionBucket
    {
        public string Code { get; set; } = string.Empty;

        public string Label { get; set; } = string.Empty;

        public int StudentCount { get; set; }
    }

    private sealed class GradeSheetSubjectBucket
    {
        public string Code { get; set; } = string.Empty;

        public string Label { get; set; } = string.Empty;

        public int RowCount { get; set; }

        public int RecordedMarksCount { get; set; }
    }

    private sealed class GradeSheetSemesterBucket
    {
        public int Semester { get; set; }

        public int RecordedMarksCount { get; set; }
    }
}
