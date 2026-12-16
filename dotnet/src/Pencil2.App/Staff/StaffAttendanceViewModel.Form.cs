using System.Globalization;
using System.Runtime.CompilerServices;
using Pencil2.App.Common.Errors;
using Pencil2.Application.Staff;
using Pencil2.Domain.Staff;
using Pencil2.Domain.Teachers;

namespace Pencil2.App.Staff;

public sealed partial class StaffAttendanceViewModel
{
    private string _typeCode = AttendanceTypeCodes.Absence;
    private string _subjectFilter = string.Empty;
    private StaffTeacherOption? _selectedTeacher;
    private AbsencePeriod _selectedPeriod = AbsencePeriod.FullDay;
    private string _fromDate = string.Empty;
    private string _toDate = string.Empty;
    private string _selectedReason = string.Empty;
    private string _arrivalTime = string.Empty;
    private string _lateMinutesText = string.Empty;
    private string _notes = string.Empty;
    private bool _acknowledgeNoTimetable;
    private string? _formError;
    private string? _teacherError;
    private string? _dateError;
    private string? _arrivalTimeError;
    private string? _lateMinutesError;
    private string? _acknowledgeError;
    private int? _editingId;
    private string _editingName = string.Empty;

    private IReadOnlyList<string> _subjectOptions = [];
    private IReadOnlyList<AttendanceTypeOption> _subjectFilterOptions = [];
    private IReadOnlyList<StaffTeacherOption> _allTeacherOptions = [];
    private IReadOnlyList<StaffTeacherOption> _teacherOptions = [];

    public IReadOnlyList<AttendanceTypeOption> TypeOptions { get; }

    public IReadOnlyList<ReasonOption> ReasonOptions { get; }

    public IReadOnlyList<PeriodOption> PeriodOptions { get; }

    public string TypeCode
    {
        get => _typeCode;
        set
        {
            string normalized = string.Equals(value, AttendanceTypeCodes.Late, StringComparison.Ordinal)
                ? AttendanceTypeCodes.Late
                : AttendanceTypeCodes.Absence;
            if (SetProperty(ref _typeCode, normalized))
            {
                OnPropertyChanged(nameof(IsLate));
                OnPropertyChanged(nameof(IsAbsence));
                OnPropertyChanged(nameof(CanEditRange));
                OnPropertyChanged(nameof(DateFieldLabel));
                OnPropertyChanged(nameof(DaysCountText));
                OnPropertyChanged(nameof(FormTitle));
                OnPropertyChanged(nameof(ShowNoTimetableAck));
                OnPropertyChanged(nameof(ShowImpactPanel));
                AcknowledgeNoTimetable = false;
                ArrivalTimeError = null;
                LateMinutesError = null;
                DateError = null;
                MarkDirty();
                TriggerImpactReload();
            }
        }
    }

    public bool IsLate => string.Equals(TypeCode, AttendanceTypeCodes.Late, StringComparison.Ordinal);

    public bool IsAbsence => !IsLate;

    public bool CanEditRange => IsAbsence && !IsEditing;

    public string DateFieldLabel => CanEditRange
        ? _localizer.GetString("StaffAttendance.DateLabelRange")
        : _localizer.GetString("StaffAttendance.DateLabelSingle");

    public string SubjectFilter
    {
        get => _subjectFilter;
        set
        {
            if (SetFormField(ref _subjectFilter, value ?? string.Empty))
            {
                TriggerSubjectReload();
            }
        }
    }

    public StaffTeacherOption? SelectedTeacher
    {
        get => _selectedTeacher;
        set
        {
            if (SetFormField(ref _selectedTeacher, value))
            {
                TeacherError = null;
                OnPropertyChanged(nameof(TeacherName));
                OnPropertyChanged(nameof(ShowImpactPanel));
                AcknowledgeNoTimetable = false;
                TriggerImpactReload();
            }
        }
    }

    public AbsencePeriod SelectedPeriod
    {
        get => _selectedPeriod;
        set
        {
            if (SetFormField(ref _selectedPeriod, value))
            {
                AcknowledgeNoTimetable = false;
                TriggerImpactReload();
            }
        }
    }

    public string FromDate
    {
        get => _fromDate;
        set
        {
            if (SetFormField(ref _fromDate, value ?? string.Empty))
            {
                DateError = null;
                OnPropertyChanged(nameof(DaysCountText));
                AcknowledgeNoTimetable = false;
                TriggerImpactReload();
            }
        }
    }

    public string ToDate
    {
        get => _toDate;
        set
        {
            if (SetFormField(ref _toDate, value ?? string.Empty))
            {
                DateError = null;
                OnPropertyChanged(nameof(DaysCountText));
                AcknowledgeNoTimetable = false;
                TriggerImpactReload();
            }
        }
    }

    public string SelectedReason
    {
        get => _selectedReason;
        set => SetFormField(ref _selectedReason, value ?? string.Empty);
    }

    public string ArrivalTime
    {
        get => _arrivalTime;
        set
        {
            if (SetFormField(ref _arrivalTime, value ?? string.Empty))
            {
                ArrivalTimeError = null;
            }
        }
    }

    public string LateMinutesText
    {
        get => _lateMinutesText;
        set
        {
            if (SetFormField(ref _lateMinutesText, value ?? string.Empty))
            {
                LateMinutesError = null;
            }
        }
    }

    public string Notes
    {
        get => _notes;
        set => SetFormField(ref _notes, value ?? string.Empty);
    }

    public bool AcknowledgeNoTimetable
    {
        get => _acknowledgeNoTimetable;
        set
        {
            if (SetFormField(ref _acknowledgeNoTimetable, value))
            {
                AcknowledgeError = null;
            }
        }
    }

    public bool ShowNoTimetableAck => !HasTimetableData;

    public string NoTimetableAckText => _localizer.GetString("StaffAttendance.AcknowledgeNoTimetable");

    public string? FormError
    {
        get => _formError;
        private set
        {
            if (SetProperty(ref _formError, value))
            {
                OnPropertyChanged(nameof(HasFormError));
                OnPropertyChanged(nameof(ShowFormErrorBanner));
            }
        }
    }

    public bool HasFormError => !string.IsNullOrEmpty(FormError);

    public string? TeacherError
    {
        get => _teacherError;
        private set
        {
            if (SetProperty(ref _teacherError, value))
            {
                OnPropertyChanged(nameof(ShowFormErrorBanner));
            }
        }
    }

    public string? DateError
    {
        get => _dateError;
        private set
        {
            if (SetProperty(ref _dateError, value))
            {
                OnPropertyChanged(nameof(ShowFormErrorBanner));
            }
        }
    }

    public string? ArrivalTimeError
    {
        get => _arrivalTimeError;
        private set
        {
            if (SetProperty(ref _arrivalTimeError, value))
            {
                OnPropertyChanged(nameof(ShowFormErrorBanner));
            }
        }
    }

    public string? LateMinutesError
    {
        get => _lateMinutesError;
        private set
        {
            if (SetProperty(ref _lateMinutesError, value))
            {
                OnPropertyChanged(nameof(ShowFormErrorBanner));
            }
        }
    }

    public string? AcknowledgeError
    {
        get => _acknowledgeError;
        private set
        {
            if (SetProperty(ref _acknowledgeError, value))
            {
                OnPropertyChanged(nameof(HasAcknowledgeError));
                OnPropertyChanged(nameof(ShowFormErrorBanner));
            }
        }
    }

    public bool HasAcknowledgeError => !string.IsNullOrEmpty(AcknowledgeError);

    private int FieldValidationErrorCount =>
        (string.IsNullOrEmpty(TeacherError) ? 0 : 1)
        + (string.IsNullOrEmpty(DateError) ? 0 : 1)
        + (string.IsNullOrEmpty(ArrivalTimeError) ? 0 : 1)
        + (string.IsNullOrEmpty(LateMinutesError) ? 0 : 1)
        + (string.IsNullOrEmpty(AcknowledgeError) ? 0 : 1);

    /// <summary>
    /// Shows the top danger InfoBar for service/business errors or when 2+ form fields fail validation
    /// (single-field errors display inline directly below their FormField per ux-rules.md).
    /// </summary>
    public bool ShowFormErrorBanner =>
        HasFormError && (FieldValidationErrorCount == 0 || FieldValidationErrorCount >= 2);

    public string FormTitle
    {
        get
        {
            if (!IsEditing)
            {
                return _localizer.GetString("StaffAttendance.FormTitleAdd");
            }

            string name = string.IsNullOrWhiteSpace(_editingName) ? TeacherName : _editingName;
            return _localizer.GetString("StaffAttendance.FormTitleEdit", name);
        }
    }

    public string SaveButtonText => IsEditing
        ? _localizer.GetString("StaffAttendance.SaveChanges")
        : _localizer.GetString("StaffAttendance.Save");

    public string EditBadgeText => _localizer.GetString("StaffAttendance.EditBadge");

    public int? EditingId
    {
        get => _editingId;
        private set
        {
            if (SetProperty(ref _editingId, value))
            {
                OnPropertyChanged(nameof(IsEditing));
                OnPropertyChanged(nameof(CanEditRange));
                OnPropertyChanged(nameof(DateFieldLabel));
                OnPropertyChanged(nameof(FormTitle));
                OnPropertyChanged(nameof(SaveButtonText));
                UpdateEditingRowMarkers();
            }
        }
    }

    public bool IsEditing => EditingId.HasValue;

    public string DaysCountText
    {
        get
        {
            if (IsLate || !TryParseDate(FromDate, out DateOnly from))
            {
                return string.Empty;
            }

            DateOnly to = TryParseDate(ToDate, out DateOnly parsedTo) ? parsedTo : from;
            if (to < from)
            {
                return string.Empty;
            }

            int calendarDays = to.DayNumber - from.DayNumber + 1;
            if (_impactSchedulableDaysCount.HasValue && HasTimetableData && SelectedTeacher is not null)
            {
                return _localizer.GetString("StaffAttendance.DaysPillDetailed", calendarDays, _impactSchedulableDaysCount.Value);
            }

            return _localizer.GetString("StaffAttendance.DaysPill", calendarDays);
        }
    }

    public IReadOnlyList<string> SubjectOptions
    {
        get => _subjectOptions;
        private set
        {
            if (SetProperty(ref _subjectOptions, value))
            {
                SubjectFilterOptions =
                [
                    new(string.Empty, _localizer.GetString("StaffAttendance.AllSubjects")),
                    .. value.Select(subject => new AttendanceTypeOption(subject, subject)),
                ];
            }
        }
    }

    public IReadOnlyList<AttendanceTypeOption> SubjectFilterOptions
    {
        get => _subjectFilterOptions;
        private set => SetProperty(ref _subjectFilterOptions, value);
    }

    public IReadOnlyList<StaffTeacherOption> TeacherOptions
    {
        get => _teacherOptions;
        private set => SetProperty(ref _teacherOptions, value);
    }

    public string TeacherName => SelectedTeacher?.Name ?? string.Empty;

    public void ResetForm()
    {
        _subjectDebouncer.Cancel();
        _isUpdatingForm = true;
        try
        {
            EditingId = null;
            _editingName = string.Empty;
            _typeCode = AttendanceTypeCodes.Absence;
            _subjectFilter = string.Empty;
            _selectedTeacher = null;
            _selectedPeriod = AbsencePeriod.FullDay;
            _fromDate = TodayText();
            _toDate = _fromDate;
            _selectedReason = string.Empty;
            _arrivalTime = string.Empty;
            _lateMinutesText = string.Empty;
            _notes = string.Empty;
            _acknowledgeNoTimetable = false;
            ClearAllFormErrors();
            if (_allTeacherOptions.Count > 0)
            {
                TeacherOptions = _allTeacherOptions;
            }
        }
        finally
        {
            _isUpdatingForm = false;
            MarkClean();
        }

        _impactDebouncer.Cancel();
        _impactRequestId++;
        ClearImpactData();
        NotifyFormPropertiesChanged();
    }

    private long _formRevision;

    private bool SetFormField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (SetProperty(ref field, value, propertyName))
        {
            if (!_isUpdatingForm)
            {
                _formRevision++;
                MarkDirty();
            }

            return true;
        }

        return false;
    }

    private void ClearAllFormErrors()
    {
        TeacherError = null;
        DateError = null;
        ArrivalTimeError = null;
        LateMinutesError = null;
        AcknowledgeError = null;
        FormError = null;
    }

    private void NotifyFormPropertiesChanged()
    {
        OnPropertyChanged(nameof(TypeCode));
        OnPropertyChanged(nameof(IsLate));
        OnPropertyChanged(nameof(IsAbsence));
        OnPropertyChanged(nameof(CanEditRange));
        OnPropertyChanged(nameof(DateFieldLabel));
        OnPropertyChanged(nameof(SubjectFilter));
        OnPropertyChanged(nameof(SelectedTeacher));
        OnPropertyChanged(nameof(TeacherName));
        OnPropertyChanged(nameof(SelectedPeriod));
        OnPropertyChanged(nameof(FromDate));
        OnPropertyChanged(nameof(ToDate));
        OnPropertyChanged(nameof(SelectedReason));
        OnPropertyChanged(nameof(ArrivalTime));
        OnPropertyChanged(nameof(LateMinutesText));
        OnPropertyChanged(nameof(Notes));
        OnPropertyChanged(nameof(DaysCountText));
        OnPropertyChanged(nameof(IsEditing));
        OnPropertyChanged(nameof(FormTitle));
        OnPropertyChanged(nameof(SaveButtonText));
        OnPropertyChanged(nameof(AcknowledgeNoTimetable));
        OnPropertyChanged(nameof(ShowNoTimetableAck));
        OnPropertyChanged(nameof(ShowImpactPanel));
    }

    private async Task LoadOptionsAsync(CancellationToken ct)
    {
        if (IsServerReadOnly)
        {
            HasTimetableData = true;
            return;
        }

        HasTimetableData = await _service.HasTimetableDataAsync(ct).ConfigureAwait(true);
        IReadOnlyList<StaffTeacherOption> allTeachers = await _service.GetTeacherOptionsAsync(null, ct).ConfigureAwait(true);
        _allTeacherOptions = allTeachers;

        IReadOnlyList<string> derivedSubjects = ExtractSubjectsFromTeachers(allTeachers);
        SubjectOptions = derivedSubjects.Count > 0
            ? derivedSubjects
            : await _service.GetSubjectOptionsAsync(ct).ConfigureAwait(true);

        TeacherOptions = string.IsNullOrWhiteSpace(SubjectFilter)
            ? allTeachers
            : await _service.GetTeacherOptionsAsync(SubjectFilter, ct).ConfigureAwait(true);
    }

    private static IReadOnlyList<string> ExtractSubjectsFromTeachers(IReadOnlyList<StaffTeacherOption> teachers)
    {
        if (teachers.Count == 0)
        {
            return [];
        }

        HashSet<string> seen = new(StringComparer.Ordinal);
        List<string> subjects = [];
        foreach (StaffTeacherOption teacher in teachers)
        {
            if (string.IsNullOrWhiteSpace(teacher.Subject))
            {
                continue;
            }

            foreach (string part in teacher.Subject.Split(','))
            {
                string trimmed = part.Trim();
                if (trimmed.Length > 0 && seen.Add(trimmed))
                {
                    subjects.Add(trimmed);
                }
            }
        }

        return [.. subjects.Order(StringComparer.Create(ArabicCulture, ignoreCase: false))];
    }

    private void TriggerSubjectReload()
    {
        if (!_isActivated || string.IsNullOrWhiteSpace(SchoolYear))
        {
            return;
        }

        string subject = SubjectFilter;
        _subjectDebouncer.Debounce(async ct =>
        {
            IReadOnlyList<StaffTeacherOption> teachers = string.IsNullOrWhiteSpace(subject)
                && _allTeacherOptions.Count > 0
                ? _allTeacherOptions
                : await _service.GetTeacherOptionsAsync(subject, ct).ConfigureAwait(true);
            ct.ThrowIfCancellationRequested();

            TeacherOptions = teachers;
            if (SelectedTeacher is { } selected
                && !teachers.Any(teacher => teacher.Id == selected.Id && teacher.Name == selected.Name))
            {
                SelectedTeacher = null;
            }
        });
    }

    private async Task SaveAsync(CancellationToken ct)
    {
        if (!CanWrite)
        {
            return;
        }

        if (!ValidateFormBeforeSave(out DateOnly from, out DateOnly? to, out int? lateMinutes, out string? firstInvalidField))
        {
            RequestFocus(firstInvalidField);
            return;
        }

        long submitted = _formRevision;
        IsSaving = true;
        try
        {
            var request = new StaffAttendanceSaveRequest(
                Id: EditingId,
                TeacherId: SelectedTeacher?.Id,
                TeacherName: TeacherName,
                Subject: SelectedTeacher?.Subject,
                Type: IsLate ? AttendanceType.Late : AttendanceType.Absence,
                Period: IsLate ? AbsencePeriod.FullDay : SelectedPeriod,
                From: from,
                To: IsLate ? null : to,
                Reason: NullIfBlank(SelectedReason),
                ArrivalTime: IsLate ? NullIfBlank(ArrivalTime) : null,
                LateDurationMinutes: IsLate ? lateMinutes : null,
                Notes: NullIfBlank(Notes),
                AcknowledgeNoTimetable: AcknowledgeNoTimetable);

            bool wasEditing = IsEditing;
            if (wasEditing)
            {
                await _service.UpdateAsync(request, ct).ConfigureAwait(true);
                string message = _localizer.GetString("StaffAttendance.Updated");
                _prompts.Toast(message);
                Announce(message);
            }
            else
            {
                StaffAttendanceSaveOutcome outcome = await _service.SaveAsync(request, ct).ConfigureAwait(true);
                if (outcome.Saved == 0 && outcome.Duplicates.Count == 0)
                {
                    FormError = _localizer.GetString("StaffAttendance.NoSchedulable");
                    return;
                }

                string message = outcome.Duplicates.Count > 0
                    ? _localizer.GetString("StaffAttendance.SavedWithDuplicates", outcome.Saved, outcome.Duplicates.Count)
                    : _localizer.GetString("StaffAttendance.Saved", outcome.Saved);
                _prompts.Toast(message);
                Announce(message);
            }

            if (_formRevision == submitted) { ResetForm(); }
            else
            {
                Announce(_localizer.CurrentCulture.TwoLetterISOLanguageName == "fr"
                    ? "Enregistrement précédent confirmé. Vérifiez les nouvelles modifications."
                    : "تم حفظ الطلب السابق. راجع التعديلات الأحدث.");
            }
            Page = 1;
            await ReloadAsync(ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException cancellation) when (ErrorClassifier.IsCancellation(cancellation))
        {
        }
        catch (Exception ex)
        {
            UserError err = DescribeError(ex);
            if (err.Kind == ErrorKind.Cancelled)
            {
                return;
            }

            FormError = err.Message;
        }
        finally
        {
            IsSaving = false;
        }
    }

    private bool ValidateFormBeforeSave(
        out DateOnly from,
        out DateOnly? to,
        out int? lateMinutes,
        out string? firstInvalidField)
    {
        ClearAllFormErrors();
        from = default;
        to = null;
        lateMinutes = null;
        firstInvalidField = null;

        List<string> errors = [];

        if (SelectedTeacher is null)
        {
            string msg = _localizer.GetString("StaffAttendance.SelectTeacherRequired");
            TeacherError = msg;
            errors.Add(msg);
            firstInvalidField = "Teacher";
        }

        if (!TryParseDate(FromDate, out from))
        {
            string msg = _localizer.GetString("StaffAttendance.InvalidDate");
            DateError = msg;
            errors.Add(msg);
            firstInvalidField ??= "Date";
        }
        else if (IsAbsence && !string.IsNullOrWhiteSpace(ToDate))
        {
            if (!TryParseDate(ToDate, out DateOnly parsedTo))
            {
                string msg = _localizer.GetString("StaffAttendance.InvalidDate");
                DateError = msg;
                errors.Add(msg);
                firstInvalidField ??= "Date";
            }
            else if (parsedTo < from)
            {
                string msg = _localizer.GetString("StaffAttendance.EndBeforeStart");
                DateError = msg;
                errors.Add(msg);
                firstInvalidField ??= "Date";
            }
            else
            {
                to = parsedTo;
            }
        }

        if (IsLate)
        {
            string trimmedArrival = ArrivalTime.Trim();
            if (string.IsNullOrEmpty(trimmedArrival))
            {
                string msg = _localizer.GetString("StaffAttendance.ArrivalTimeRequired");
                ArrivalTimeError = msg;
                errors.Add(msg);
                firstInvalidField ??= "ArrivalTime";
            }
            else if (!TimeOnly.TryParseExact(trimmedArrival, "HH:mm", Invariant, DateTimeStyles.None, out _))
            {
                string msg = _localizer.GetString("StaffAttendance.InvalidArrivalTime");
                ArrivalTimeError = msg;
                errors.Add(msg);
                firstInvalidField ??= "ArrivalTime";
            }

            if (!int.TryParse(LateMinutesText.Trim(), NumberStyles.Integer, Invariant, out int minutes))
            {
                string msg = _localizer.GetString("StaffAttendance.InvalidMinutes");
                LateMinutesError = msg;
                errors.Add(msg);
                firstInvalidField ??= "LateMinutes";
            }
            else if (minutes is < 1 or > 480)
            {
                string msg = _localizer.GetString("StaffAttendance.InvalidMinutesRange");
                LateMinutesError = msg;
                errors.Add(msg);
                firstInvalidField ??= "LateMinutes";
            }
            else
            {
                lateMinutes = minutes;
            }
        }

        if (!HasTimetableData && !AcknowledgeNoTimetable)
        {
            string msg = _localizer.GetString("StaffAttendance.AcknowledgeRequired");
            AcknowledgeError = msg;
            errors.Add(msg);
            firstInvalidField ??= "Acknowledge";
        }

        if (errors.Count == 0)
        {
            return true;
        }

        FormError = errors.Count == 1
            ? errors[0]
            : _localizer.GetString("StaffAttendance.MultipleErrorsSummary");
        return false;
    }

    private void CancelEdit() => ResetForm();

    private void EditRow(StaffAttendanceGridRow? row)
    {
        if (row is null || !CanWrite)
        {
            return;
        }

        _subjectDebouncer.Cancel();
        StaffAttendanceRecord record = row.Record;
        IsFormExpanded = true;

        _isUpdatingForm = true;
        try
        {
            EditingId = record.Id;
            _editingName = record.TeacherName ?? string.Empty;
            _typeCode = record.Type == AttendanceType.Late
                ? AttendanceTypeCodes.Late
                : AttendanceTypeCodes.Absence;
            _subjectFilter = string.Empty;
            if (_allTeacherOptions.Count > 0)
            {
                TeacherOptions = _allTeacherOptions;
            }

            _selectedTeacher = ResolveTeacherOption(record);
            _selectedPeriod = record.AbsencePeriod;
            string recordDate = FormatDate(record.AttendanceDate);
            _fromDate = recordDate;
            _toDate = recordDate;
            _selectedReason = string.Equals(
                record.Reason, StaffAttendanceReasons.MedicalCertificateLabel, StringComparison.Ordinal)
                ? StaffAttendanceReasons.MedicalValue
                : record.Reason ?? string.Empty;
            _arrivalTime = record.ArrivalTime ?? string.Empty;
            _lateMinutesText = record.LateDuration?.ToString(Invariant) ?? string.Empty;
            _notes = record.Notes ?? string.Empty;
            _acknowledgeNoTimetable = false;
            ClearAllFormErrors();
        }
        finally
        {
            _isUpdatingForm = false;
            MarkClean();
        }

        NotifyFormPropertiesChanged();
        TriggerImpactReload();
        RequestFocus("Teacher");
    }

    private StaffTeacherOption ResolveTeacherOption(StaffAttendanceRecord record)
    {
        StaffTeacherOption? existing = TeacherOptions.FirstOrDefault(option =>
            (record.TeacherId is not null && option.Id == record.TeacherId)
            || (record.TeacherId is null && string.Equals(option.Name, record.TeacherName, StringComparison.Ordinal)));
        if (existing is not null)
        {
            return existing;
        }

        var added = new StaffTeacherOption(record.TeacherId, record.TeacherName ?? string.Empty, record.Subject);
        TeacherOptions = [added, .. TeacherOptions];
        return added;
    }
}
