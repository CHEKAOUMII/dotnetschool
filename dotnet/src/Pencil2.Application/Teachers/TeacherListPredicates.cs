namespace Pencil2.Application.Teachers;

/// <summary>
/// Pure staff-list predicates ported from teachers-list.js
/// (`isSurplusTeacher`, `isMale`/`isFemale`, `isTeachingRole`, `applyFilters`).
/// </summary>
public static class TeacherListPredicates
{
    public static bool IsSurplus(TeacherListItem teacher)
    {
        ArgumentNullException.ThrowIfNull(teacher);
        if (teacher.SurplusFlag)
        {
            return true;
        }

        string combined = string.Concat(
            teacher.Position ?? string.Empty, " ",
            teacher.Statut ?? string.Empty, " ",
            teacher.FunctionTitle ?? string.Empty).ToLowerInvariant();
        return combined.Contains("surnombre", StringComparison.Ordinal)
            || combined.Contains("excédentaire", StringComparison.Ordinal)
            || combined.Contains("excedentaire", StringComparison.Ordinal)
            || combined.Contains("فائض", StringComparison.Ordinal);
    }

    public static bool IsMale(string? gender) => ClassifyGender(gender) == TeacherGenderKind.Male;

    public static bool IsFemale(string? gender) => ClassifyGender(gender) == TeacherGenderKind.Female;

    public static TeacherGenderKind ClassifyGender(string? gender)
    {
        string g = gender ?? string.Empty;
        // Legacy stores "1"/"2" or Arabic labels; a combined "12" must not
        // satisfy both predicates (M: male/female totals could exceed total).
        if (g.Contains('1') || g.Contains("ذكر", StringComparison.Ordinal))
        {
            return TeacherGenderKind.Male;
        }

        return g.Contains('2') || g.Contains("أنثى", StringComparison.Ordinal)
            ? TeacherGenderKind.Female
            : TeacherGenderKind.Unknown;
    }

    public static bool IsTeachingRole(string? functionTitle)
    {
        string fn = (functionTitle ?? string.Empty).ToLowerInvariant();
        return fn.Contains("مدرس", StringComparison.Ordinal)
            || fn.Contains("enseignant", StringComparison.Ordinal)
            || fn.Contains("surnombre", StringComparison.Ordinal)
            || fn.Contains("فائض", StringComparison.Ordinal);
    }

    public static string? SubjectLabel(string? specialtySubject, string? subject)
    {
        if (!string.IsNullOrWhiteSpace(specialtySubject))
        {
            return specialtySubject;
        }

        return string.IsNullOrWhiteSpace(subject) ? null : subject;
    }

    public static string SourceLabel(string? source) => source switch
    {
        TeacherQuery.SourceMinistryFile => "الوزارة",
        TeacherQuery.SourceFet => "FET",
        _ => "يدوي"
    };

    public static bool MatchesText(TeacherListItem teacher, string query)
    {
        ArgumentNullException.ThrowIfNull(teacher);
        ArgumentNullException.ThrowIfNull(query);
        string q = query.Trim().ToLowerInvariant();
        if (q.Length == 0)
        {
            return true;
        }

        string haystack = string.Join(' ', new[]
        {
            teacher.FullName, teacher.FullNameFr, teacher.Ppr, teacher.Subject,
            teacher.SpecialtySubject, teacher.Phone, teacher.Cin
        }.Where(s => !string.IsNullOrEmpty(s))).ToLowerInvariant();
        return haystack.Contains(q, StringComparison.Ordinal);
    }

    public static bool Matches(TeacherListItem teacher, TeacherQuery query)
    {
        ArgumentNullException.ThrowIfNull(teacher);
        ArgumentNullException.ThrowIfNull(query);
        return MatchesText(teacher, query.Text)
            && MatchesExactFilters(teacher, query)
            && MatchesGenderFilter(teacher.Gender, query.Gender)
            && MatchesFunctionFilter(teacher.IsTeachingRole, query.Function)
            && (!query.SurplusOnly || teacher.IsSurplus);
    }

    private static bool MatchesExactFilters(TeacherListItem teacher, TeacherQuery query) =>
        (query.Cadre.Length == 0 || string.Equals(teacher.Cadre, query.Cadre, StringComparison.Ordinal))
        && (query.Source.Length == 0 || string.Equals(teacher.Source, query.Source, StringComparison.Ordinal))
        && (query.Subject.Length == 0 || string.Equals(teacher.SubjectLabel, query.Subject, StringComparison.Ordinal));

    private static bool MatchesGenderFilter(string? teacherGender, string genderFilter)
    {
        if (string.Equals(genderFilter, TeacherQuery.GenderMale, StringComparison.Ordinal))
        {
            return IsMale(teacherGender);
        }

        if (string.Equals(genderFilter, TeacherQuery.GenderFemale, StringComparison.Ordinal))
        {
            return IsFemale(teacherGender);
        }

        return true;
    }

    private static bool MatchesFunctionFilter(bool isTeachingRole, string functionFilter)
    {
        if (string.Equals(functionFilter, TeacherQuery.FunctionTeaching, StringComparison.Ordinal))
        {
            return isTeachingRole;
        }

        if (string.Equals(functionFilter, TeacherQuery.FunctionNonTeaching, StringComparison.Ordinal))
        {
            return !isTeachingRole;
        }

        return true;
    }

    public static IReadOnlyList<TeacherListItem> Apply(
        IEnumerable<TeacherListItem> items, TeacherQuery query)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(query);
        return items.Where(t => Matches(t, query)).ToList();
    }

    public static TeacherStats ComputeStats(IEnumerable<TeacherListItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        int total = 0;
        int agent = 0;
        int male = 0;
        int female = 0;
        int surplus = 0;
        foreach (TeacherListItem t in items)
        {
            total++;
            if (string.Equals(t.Source, TeacherQuery.SourceMinistryFile, StringComparison.Ordinal))
            {
                agent++;
            }

            if (IsMale(t.Gender))
            {
                male++;
            }

            if (IsFemale(t.Gender))
            {
                female++;
            }

            if (t.IsSurplus)
            {
                surplus++;
            }
        }

        return new TeacherStats(total, agent, male, female, surplus);
    }

    public static IReadOnlyList<string> DistinctCadres(IEnumerable<TeacherListItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return items.Select(t => t.Cadre)
            .Where(c => !string.IsNullOrEmpty(c))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList()!;
    }

    public static IReadOnlyList<string> DistinctSubjects(IEnumerable<TeacherListItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return items.Select(t => t.SubjectLabel)
            .Where(s => !string.IsNullOrEmpty(s))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList()!;
    }
}
