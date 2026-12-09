using Pencil2.Application.Profile;
using Pencil2.Application.Students;
using Pencil2.Contracts;
using Pencil2.Domain.Students;

namespace Pencil2.App.StudentProfile;

/// <summary>
/// Projects the server profile overview onto <see cref="StudentProfileDto"/> without grades, absences,
/// or sensitive tab payloads.
/// </summary>
public static class StudentProfileOverviewMapper
{
    public static StudentProfileDto ToDto(StudentProfileOverviewResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        if (!response.IdentityAvailable || !response.Found || response.Header is null)
        {
            bool identityAvailable = response.IdentityAvailable && !response.Found && response.Header is null;
            return Empty(identityAvailable);
        }

        StudentProfileHeaderDto header = response.Header;
        StudentDto student = new(
            header.Id,
            header.Code,
            header.FullName,
            FamilyName: null,
            header.BirthDate,
            header.BirthPlace,
            header.Gender,
            header.Section,
            header.Level,
            SchoolName: string.Empty,
            response.SchoolYear,
            header.Status,
            header.RegistrationType,
            response.CycleCode);
        ProfileEnrollment[] history = response.History
            .Select(row => new ProfileEnrollment(
                row.SchoolYear,
                row.Section,
                row.Level,
                StudentStatusCodes.Parse(row.Status)))
            .ToArray();
        return new StudentProfileDto(
            student,
            IdentityAvailable: true,
            Averages: null,
            Subjects: [],
            SubjectAverages: new Dictionary<string, double>(),
            GradesAvailable: false,
            RulesAvailable: false,
            Preliminary: false,
            JustifiedHours: 0,
            UnjustifiedHours: 0,
            AbsenceMonths: [],
            AbsencesAvailable: false,
            history,
            HistoryAvailable: true);
    }

    private static StudentProfileDto Empty(bool identityAvailable) =>
        new(
            Student: null,
            identityAvailable,
            Averages: null,
            Subjects: [],
            SubjectAverages: new Dictionary<string, double>(),
            GradesAvailable: false,
            RulesAvailable: false,
            Preliminary: false,
            JustifiedHours: 0,
            UnjustifiedHours: 0,
            AbsenceMonths: [],
            AbsencesAvailable: false,
            History: [],
            HistoryAvailable: false);
}
