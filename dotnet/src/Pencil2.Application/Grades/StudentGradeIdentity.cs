using System.Globalization;
using Pencil2.Application.Grading;
using Pencil2.Domain.Grading;

namespace Pencil2.Application.Grades;

internal sealed record StudentGradeSubjectGroup(
    string Subject, string? SubjectCode, IReadOnlyList<GradeRecord> Grades);

internal static class StudentGradeIdentity
{
    private const string UnresolvedSubject = "غير محدد";

    public static List<GradeRecord> Deduplicate(IEnumerable<GradeRecord> grades)
    {
        List<ResolvedGrade> resolved = grades.Select((grade, index) => Resolve(grade, index)).ToList();
        Dictionary<(string Subject, string Semester), int> subjectRows = [];
        foreach (ResolvedGrade row in resolved)
        {
            var key = (row.SubjectKey, row.Semester);
            subjectRows[key] = subjectRows.GetValueOrDefault(key) + 1;
        }

        Dictionary<(string Subject, string Assessment, string Semester), ResolvedGrade> dedup = [];
        foreach (ResolvedGrade row in resolved)
        {
            string assessment = row.Assessment
                ?? (subjectRows[(row.SubjectKey, row.Semester)] == 1
                    ? "EXAM_1"
                    : "LEGACY:" + (row.Grade.Subject ?? string.Empty).Trim());
            var key = (row.SubjectKey, assessment, row.Semester);
            if (!dedup.TryGetValue(key, out ResolvedGrade? current)
                || IsPreferred(row.Grade, row.Position, current.Grade, current.Position))
            {
                dedup[key] = row;
            }
        }

        return dedup.Values.Select(row => row.Grade).ToList();
    }

    public static IReadOnlyList<StudentGradeSubjectGroup> GroupBySubject(
        IEnumerable<GradeRecord> grades)
    {
        Dictionary<string, SubjectGroupBuilder> groups = new(StringComparer.Ordinal);
        foreach (GradeRecord grade in grades)
        {
            ResolvedGrade resolved = Resolve(grade, position: 0);
            if (!groups.TryGetValue(resolved.SubjectKey, out SubjectGroupBuilder? group))
            {
                group = new SubjectGroupBuilder(resolved.DisplaySubject, resolved.SubjectCode);
                groups[resolved.SubjectKey] = group;
            }

            group.Add(resolved);
        }

        return groups
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => pair.Value.Build())
            .ToArray();
    }

    public static string? ResolveAssessment(GradeRecord grade)
    {
        string? explicitCode = NormalizeCode(grade.Assessment);
        return explicitCode ?? NormalizeCode(LegacyAssessmentSuffix.Parse(grade.Subject));
    }

    public static string NormalizeSemester(string? semester)
    {
        string value = (semester ?? string.Empty).Trim();
        if (value.Length == 0)
        {
            return "0";
        }

        if (ParseSemesterNumber(value) is { } parsed
            && double.IsFinite(parsed)
            && parsed >= int.MinValue
            && parsed <= int.MaxValue
            && parsed == Math.Truncate(parsed))
        {
            return ((int)parsed).ToString(CultureInfo.InvariantCulture);
        }

        return value;
    }

    internal static int? TrySemester(string? semester) =>
        ParseSemesterNumber(semester?.Trim()) switch
        {
            1 => 1,
            2 => 2,
            _ => null,
        };

    private static double? ParseSemesterNumber(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed)
            ? parsed
            : null;

    private static ResolvedGrade Resolve(GradeRecord grade, int position)
    {
        string? explicitCode = NormalizeCode(grade.SubjectCode);
        string legacySubject = SubjectAveraging.NormalizeSubjectName(grade.Subject);
        string? subjectCode = explicitCode ?? MassarSubjectAliases.ResolveCode(legacySubject);
        string displaySubject = SubjectCatalog.GetLabel(subjectCode) ?? legacySubject;
        if (displaySubject.Length == 0)
        {
            displaySubject = UnresolvedSubject;
        }

        string subjectKey = subjectCode is not null
            ? "CODE:" + subjectCode
            : "LEGACY:" + displaySubject;
        return new ResolvedGrade(
            grade,
            subjectKey,
            subjectCode,
            displaySubject,
            ResolveAssessment(grade),
            NormalizeSemester(grade.Semester),
            position);
    }

    internal static bool IsPreferred(
        GradeRecord candidate, int candidatePosition, GradeRecord current, int currentPosition)
    {
        // Stored canonical identity outranks a legacy projection even when the
        // latter has newer persistence metadata. Fully legacy duplicates retain
        // the old last-row store order; resolved rows use stable provenance.
        int candidateStrength = IdentityStrength(candidate);
        int comparison = candidateStrength.CompareTo(IdentityStrength(current));
        if (comparison != 0)
        {
            return comparison > 0;
        }

        comparison = candidate.UpdatedAt.CompareTo(current.UpdatedAt);
        if (comparison != 0)
        {
            return comparison > 0;
        }

        comparison = candidate.CreatedAt.CompareTo(current.CreatedAt);
        if (comparison != 0)
        {
            return comparison > 0;
        }

        comparison = candidate.Id.CompareTo(current.Id);
        if (comparison != 0)
        {
            return comparison > 0;
        }

        if (candidateStrength == 0)
        {
            return candidatePosition > currentPosition;
        }

        return string.CompareOrdinal(StableTieBreaker(candidate), StableTieBreaker(current)) > 0;
    }

    private static int IdentityStrength(GradeRecord grade) =>
        (string.IsNullOrWhiteSpace(grade.SubjectCode) ? 0 : 2)
        + (string.IsNullOrWhiteSpace(grade.Assessment) ? 0 : 1);

    private static string StableTieBreaker(GradeRecord grade) =>
        string.Join(
            "\u001f",
            grade.SubjectCode?.Trim(),
            grade.Assessment?.Trim(),
            grade.Subject?.Trim(),
            grade.Semester?.Trim(),
            grade.Grade?.ToString("R", CultureInfo.InvariantCulture),
            grade.Absence?.Trim(),
            grade.SourceSha256?.Trim(),
            grade.SourceFileName?.Trim());

    private static string? NormalizeCode(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToUpperInvariant();

    private sealed record ResolvedGrade(
        GradeRecord Grade,
        string SubjectKey,
        string? SubjectCode,
        string DisplaySubject,
        string? Assessment,
        string Semester,
        int Position);

    private sealed class SubjectGroupBuilder(string displaySubject, string? subjectCode)
    {
        private readonly List<GradeRecord> _grades = [];
        private string _displaySubject = displaySubject;

        public void Add(ResolvedGrade resolved)
        {
            if (string.CompareOrdinal(resolved.DisplaySubject, _displaySubject) < 0)
            {
                _displaySubject = resolved.DisplaySubject;
            }
            _grades.Add(resolved.Grade);
        }

        public StudentGradeSubjectGroup Build() =>
            new(_displaySubject, subjectCode, _grades);
    }
}
