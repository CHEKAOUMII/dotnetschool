using System.Globalization;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;

namespace Pencil2.Application.Timetable;

/// <summary>
/// Service port for providing candidate teachers for timetable redistribution.
/// Populates candidates from active cycle-affiliated DB teachers and specialty assignments,
/// and flags alternative-specialty teachers with a visible warning.
/// </summary>
public interface ICandidateTeachersProvider
{
    /// <summary>
    /// Returns candidate teachers for a specific subject and education cycle,
    /// distinguishing matching specialty from alternative specialty teachers.
    /// </summary>
    IReadOnlyList<RedistributionCandidateTeacher> GetCandidateTeachers(
        string schoolYear,
        string cycleCode,
        TimetableDocument document,
        string subjectCode,
        string subjectName);

    /// <summary>
    /// Returns all active, cycle-affiliated candidate teachers for the school year and education cycle.
    /// </summary>
    IReadOnlyList<RedistributionCandidateTeacher> GetAllCandidateTeachers(
        string schoolYear,
        string cycleCode,
        TimetableDocument document);
}

/// <summary>
/// Authoritative provider for timetable redistribution candidate teachers.
/// Derives candidates from active cycle-affiliated database teachers and active timetable document metadata.
/// </summary>
public sealed class TimetableCandidateTeachersProvider : ICandidateTeachersProvider
{
    private readonly ITeacherRepository? _teacherRepository;
    private static readonly StringComparer ArabicComparer = StringComparer.Create(new CultureInfo("ar"), false);

    public TimetableCandidateTeachersProvider(ITeacherRepository? teacherRepository = null)
    {
        _teacherRepository = teacherRepository;
    }

    public IReadOnlyList<RedistributionCandidateTeacher> GetAllCandidateTeachers(
        string schoolYear,
        string cycleCode,
        TimetableDocument document)
    {
        return BuildMasterCandidateList(schoolYear, cycleCode, document);
    }

    public IReadOnlyList<RedistributionCandidateTeacher> GetCandidateTeachers(
        string schoolYear,
        string cycleCode,
        TimetableDocument document,
        string subjectCode,
        string subjectName)
    {
        return OrderCandidatesForSubject(
            BuildMasterCandidateList(schoolYear, cycleCode, document),
            subjectCode,
            subjectName);
    }

    public static IReadOnlyList<RedistributionCandidateTeacher> OrderCandidatesForSubject(
        IReadOnlyList<RedistributionCandidateTeacher> masterList,
        string subjectCode,
        string subjectName)
    {
        ArgumentNullException.ThrowIfNull(masterList);

        string normRowSubject = LookupNormalizer.Normalize(subjectName);
        string normRowCode = LookupNormalizer.Normalize(subjectCode);

        var matching = new List<RedistributionCandidateTeacher>();
        var alternatives = new List<RedistributionCandidateTeacher>();

        foreach (var candidate in masterList)
        {
            string specialty = candidate.SpecialtySubject ?? string.Empty;
            string normSpecialty = LookupNormalizer.Normalize(specialty);

            bool isMatch = string.IsNullOrEmpty(normSpecialty)
                || normSpecialty == normRowSubject
                || (!string.IsNullOrEmpty(normRowCode) && normSpecialty == normRowCode)
                || (!string.IsNullOrEmpty(normRowSubject) && (normRowSubject.Contains(normSpecialty, StringComparison.Ordinal) || normSpecialty.Contains(normRowSubject, StringComparison.Ordinal)));

            if (isMatch)
            {
                matching.Add(candidate with { IsAlternativeSpecialty = false, Warning = null });
            }
            else
            {
                alternatives.Add(candidate with
                {
                    IsAlternativeSpecialty = true,
                    Warning = $"تخصص: {specialty}"
                });
            }
        }

        matching.Sort((a, b) => ArabicComparer.Compare(a.DisplayName, b.DisplayName));
        alternatives.Sort((a, b) => ArabicComparer.Compare(a.DisplayName, b.DisplayName));

        var combined = new List<RedistributionCandidateTeacher>(matching.Count + alternatives.Count);
        combined.AddRange(matching);
        combined.AddRange(alternatives);
        return combined;
    }

    private List<RedistributionCandidateTeacher> BuildMasterCandidateList(
        string schoolYear,
        string cycleCode,
        TimetableDocument document)
    {
        if (_teacherRepository is null
            || string.IsNullOrWhiteSpace(schoolYear)
            || string.IsNullOrWhiteSpace(cycleCode))
        {
            return [];
        }

        var keysById = new Dictionary<int, string>();
        foreach (var (key, meta) in document.TeacherMetaByKey)
        {
            if (meta.TeacherId is > 0)
            {
                keysById.TryAdd(meta.TeacherId.Value, key);
            }
        }
        foreach (var activity in document.Activities)
        {
            if (activity.Teacher?.TeacherId is > 0)
            {
                keysById.TryAdd(activity.Teacher.TeacherId.Value, activity.TeacherKey);
            }
        }

        return _teacherRepository.ListActiveForCycle(schoolYear.Trim(), cycleCode.Trim())
            .Where(teacher => teacher.DeletedAt is null
                && teacher.Active
                && teacher.Id > 0
                && !string.IsNullOrWhiteSpace(teacher.FullName))
            .Select(teacher => new RedistributionCandidateTeacher(
                TeacherId: teacher.Id,
                TeacherKey: keysById.GetValueOrDefault(teacher.Id) ?? $"dbteacher:{teacher.Id}",
                DisplayName: teacher.FullName.Trim(),
                SpecialtySubject: (teacher.SpecialtySubject ?? teacher.Subject)?.Trim(),
                IsAlternativeSpecialty: false))
            .ToList();
    }
}
