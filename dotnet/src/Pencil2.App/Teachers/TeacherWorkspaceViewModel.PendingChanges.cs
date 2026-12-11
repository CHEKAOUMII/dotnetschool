using Pencil2.Application.Teachers;

namespace Pencil2.App.Teachers;

public sealed partial class TeacherWorkspaceViewModel
{
    private ProfileFormState? _savedProfileForm;
    private bool _lastReportedDirty;

    public override bool IsDirty => HasPendingChanges;

    public bool HasPendingChanges => _editor?.IsDirty == true
        || (_savedProfileForm is not null && !_savedProfileForm.Matches(CaptureProfileForm()));

    private void NotifyDirtyChanged()
    {
        bool current = IsDirty;
        if (_lastReportedDirty != current)
        {
            _lastReportedDirty = current;
            OnPropertyChanged(nameof(IsDirty));
        }
    }

    private bool EnsureProfileSaved()
    {
        if (_savedProfileForm is null || _savedProfileForm.Matches(CaptureProfileForm()))
        {
            return true;
        }
        ReportFailure("توجد تعديلات غير محفوظة في الورقة الشخصية. اضغط «حفظ الورقة» قبل المعاينة أو الطباعة أو تحديث البيانات أو الرجوع إلى اللائحة.");
        return false;
    }

    private ProfileFormState CaptureProfileForm() => new(
        [Nationality, SalaryScale, InstitutionAppointmentDate,
         LastAcademicQualificationType, LastAcademicQualificationTitle,
         LastAcademicQualificationSpecialty, LastAcademicQualificationInstitution,
         LastAcademicQualificationYear, LastProfessionalQualificationTitle,
         LastProfessionalQualificationSpecialty, LastProfessionalQualificationInstitution,
         LastProfessionalQualificationYear, InspectionScoreText, InspectionYear,
         AdministrativeScoreText, ChildrenCountText, SpouseEmploymentOption, SpousePpr,
         WeeklySupportHoursText, WeeklyActivityHoursText, SupportNote, ActivityNote, Notes],
        SelectedReferenceOption?.Hours,
        Qualifications.Select(row => row.ToEntry()).ToArray(),
        ServiceHistory.Select(row => row.ToEntry()).ToArray());

    private sealed record ProfileFormState(
        string?[] Fields,
        int? ReferenceHours,
        TeacherQualificationEntry[] Qualifications,
        TeacherServiceEntry[] ServiceHistory)
    {
        public bool Matches(ProfileFormState other) =>
            ReferenceHours == other.ReferenceHours
            && Fields.SequenceEqual(other.Fields)
            && Qualifications.SequenceEqual(other.Qualifications)
            && ServiceHistory.SequenceEqual(other.ServiceHistory);
    }
}
