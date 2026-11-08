// Shared staff/students reconstruction (§5.6 / rebuild plan §6.5b): @mention index for
// the daily-report note box. Legacy sources: staff-daily-report.js mention caches
// (teachers, inspectors, subjects, all sections) with caps 8/4/4 and no cap on
// sections; extended with students (cap 6) for disciplinary/incident/activity mentions.
// A mention is saved only when "@name" is still present in the note text.
using Pencil2.Application.Auth;
using Pencil2.Application.Students;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Students;
using Pencil2.Domain.Teachers;

namespace Pencil2.Application.Staff;

/// <summary>One resolvable @mention target.</summary>
public sealed record MentionCandidate(string Type, int? Id, string Name);

/// <summary>Section names of the active year/cycle (kept behind a narrow seam for tests).</summary>
public interface IStaffSectionCatalog
{
    Task<IReadOnlyList<string>> ListAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default);
}

/// <summary>Section list derived from the students' section/level rows (legacy all-sections cache).</summary>
public sealed class StudentSectionCatalog(IStudentRepository students) : IStaffSectionCatalog
{
    private readonly IStudentRepository _students = students;

    public async Task<IReadOnlyList<string>> ListAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        IReadOnlyList<(string Section, string? Level)> rows =
            await _students.ListSectionLevelsAsync(schoolYear, cycleCode, ct).ConfigureAwait(false);
        return rows
            .Select(row => row.Section?.Trim() ?? string.Empty)
            .Where(section => section.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();
    }
}

public interface IMentionIndex
{
    /// <summary>Autocomplete candidates of one type, filtered by a case-insensitive
    /// substring and capped by the caller's limit.</summary>
    Task<IReadOnlyList<MentionCandidate>> SearchAsync(
        string query, string? type, int limit, CancellationToken ct = default);

    /// <summary>Mentions still present as "@name" in the text (a removed mention is not
    /// returned). Caps: teachers 8, inspectors 4, subjects 4, students 6, all sections.</summary>
    Task<IReadOnlyList<MentionCandidate>> ResolveAsync(string text, CancellationToken ct = default);
}

public sealed class MentionIndex : IMentionIndex
{
    public const string Teacher = "teacher";
    public const string Inspector = "inspector";
    public const string Subject = "subject";
    public const string Section = "section";
    public const string Student = "student";

    private readonly ITeacherRepository _teachers;
    private readonly IInspectorRepository _inspectors;
    private readonly IStaffSectionCatalog _sections;
    private readonly IActorProvider _actor;
    private readonly ISchoolYearProvider _schoolYears;
    private readonly IStudentRepository? _students;

    public MentionIndex(
        ITeacherRepository teachers,
        IInspectorRepository inspectors,
        IStaffSectionCatalog sections,
        IActorProvider actor,
        ISchoolYearProvider schoolYears,
        IStudentRepository? students = null)
    {
        ArgumentNullException.ThrowIfNull(teachers);
        ArgumentNullException.ThrowIfNull(inspectors);
        ArgumentNullException.ThrowIfNull(sections);
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(schoolYears);
        _teachers = teachers;
        _inspectors = inspectors;
        _sections = sections;
        _actor = actor;
        _schoolYears = schoolYears;
        _students = students;
    }

    public async Task<IReadOnlyList<MentionCandidate>> SearchAsync(
        string query, string? type, int limit, CancellationToken ct = default)
    {
        string text = NormalizeQuery(query);
        IReadOnlyList<MentionCandidate> candidates = await BuildAsync(type, ct).ConfigureAwait(false);
        IEnumerable<MentionCandidate> filtered = text.Length == 0
            ? candidates
            : candidates.Where(candidate =>
                candidate.Name.Contains(text, StringComparison.OrdinalIgnoreCase));
        return limit <= 0 ? filtered.ToList() : filtered.Take(limit).ToList();
    }

    [ReadOnlyOperation]
    public async Task<IReadOnlyList<MentionCandidate>> ResolveAsync(
        string text, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        List<MentionCandidate> resolved = [];
        resolved.AddRange(ResolveType(
            await BuildAsync(Teacher, ct).ConfigureAwait(false), text, MentionLimits.Teachers));
        resolved.AddRange(ResolveType(
            await BuildAsync(Inspector, ct).ConfigureAwait(false), text, MentionLimits.Inspectors));
        resolved.AddRange(ResolveType(
            await BuildAsync(Subject, ct).ConfigureAwait(false), text, MentionLimits.Subjects));
        resolved.AddRange(ResolveType(
            await BuildAsync(Section, ct).ConfigureAwait(false), text, MentionLimits.Sections));
        if (_students is not null)
        {
            resolved.AddRange(ResolveType(
                await BuildAsync(Student, ct).ConfigureAwait(false), text, MentionLimits.Students));
        }

        return resolved;
    }

    private static List<MentionCandidate> ResolveType(
        IReadOnlyList<MentionCandidate> candidates, string text, int limit)
    {
        List<MentionCandidate> matches = [];
        // Longest names first so "@أحمد علي" is preferred over "@أحمد" when both are
        // present; like legacy, both are accepted when both substrings exist.
        foreach (MentionCandidate candidate in candidates
            .OrderByDescending(candidate => candidate.Name.Length)
            .ThenBy(candidate => candidate.Name, StringComparer.Ordinal))
        {
            if (matches.Count >= limit)
            {
                break;
            }

            if (text.Contains(string.Concat("@", candidate.Name), StringComparison.OrdinalIgnoreCase))
            {
                matches.Add(candidate);
            }
        }

        return matches;
    }

    private async Task<IReadOnlyList<MentionCandidate>> BuildAsync(
        string? type, CancellationToken ct)
    {
        string year = await RequireYearAsync(ct).ConfigureAwait(false);
        string cycle = _actor.Current.CycleCode?.Trim() ?? string.Empty;

        switch (type)
        {
            case Teacher:
                return _teachers.List(year, ct)
                    .Where(teacher => teacher.DeletedAt is null)
                    .Select(teacher => new MentionCandidate(
                        Teacher, teacher.Id, teacher.FullName?.Trim() ?? string.Empty))
                    .Where(candidate => candidate.Name.Length > 0)
                    .GroupBy(candidate => candidate.Id)
                    .Select(group => group.First())
                    .OrderBy(candidate => candidate.Name, StringComparer.Ordinal)
                    .ToList();

            case Inspector:
                IReadOnlyList<Inspector> inspectors =
                    await _inspectors.ListAsync(year, ct).ConfigureAwait(false);
                return inspectors
                    .Select(inspector => new MentionCandidate(
                        Inspector, inspector.Id, inspector.FullName?.Trim() ?? string.Empty))
                    .Where(candidate => candidate.Name.Length > 0)
                    .OrderBy(candidate => candidate.Name, StringComparer.Ordinal)
                    .ToList();

            case Subject:
                return SubjectCatalog.CodeToLabel.Values
                    .Select(label => label.Trim())
                    .Where(label => label.Length > 0)
                    .Distinct(StringComparer.Ordinal)
                    .Order(StringComparer.Ordinal)
                    .Select(label => new MentionCandidate(Subject, null, label))
                    .ToList();

            case Section when cycle.Length > 0:
                IReadOnlyList<string> sections =
                    await _sections.ListAsync(year, cycle, ct).ConfigureAwait(false);
                return sections
                    .Select(section => section.Trim())
                    .Where(section => section.Length > 0)
                    .Distinct(StringComparer.Ordinal)
                    .Order(StringComparer.Ordinal)
                    .Select(section => new MentionCandidate(Section, null, section))
                    .ToList();

            case Section:
                return [];

            case Student when _students is not null && cycle.Length > 0:
                IReadOnlyList<Pencil2.Domain.Students.Student> students =
                    await _students.ListByYearAsync(year, cycle, ct).ConfigureAwait(false);
                return students
                    .Where(student => student.DeletedAt is null && student.Status == StudentStatus.Active)
                    .Select(student => new MentionCandidate(
                        Student, (int)student.Id, student.FullName?.Trim() ?? string.Empty))
                    .Where(candidate => candidate.Name.Length > 0)
                    .DistinctBy(candidate => candidate.Name, StringComparer.Ordinal)
                    .OrderBy(candidate => candidate.Name, StringComparer.Ordinal)
                    .ToList();

            case Student:
                return [];

            default:
                List<MentionCandidate> all = [];
                all.AddRange(await BuildAsync(Teacher, ct).ConfigureAwait(false));
                all.AddRange(await BuildAsync(Inspector, ct).ConfigureAwait(false));
                all.AddRange(await BuildAsync(Subject, ct).ConfigureAwait(false));
                all.AddRange(await BuildAsync(Section, ct).ConfigureAwait(false));
                all.AddRange(await BuildAsync(Student, ct).ConfigureAwait(false));
                return all
                    .OrderBy(candidate => candidate.Name, StringComparer.Ordinal)
                    .ToList();
        }
    }

    private async Task<string> RequireYearAsync(CancellationToken ct)
    {
        string? year = await _schoolYears.GetActiveAsync(ct).ConfigureAwait(false);
        return string.IsNullOrWhiteSpace(year) ? string.Empty : year.Trim();
    }

    private static string NormalizeQuery(string? query)
    {
        string text = query?.Trim() ?? string.Empty;
        return text.StartsWith('@') ? text[1..].Trim() : text;
    }
}
