// Save/edit, return navigation, and document actions for the teacher profile page.
using System.Globalization;
using Pencil2.App.Common.Documents;
using Pencil2.App.Teachers.Documents;
using Pencil2.Application.SettingsMin;
using Pencil2.App.Services;
using Pencil2.Application.Teachers;

namespace Pencil2.App.Teachers;

public sealed partial class TeacherWorkspaceViewModel
{
    private void RequestReturnToList()
    {
        if (_editor?.IsDirty == true)
        {
            Feedback("احفظ تعديل البيانات الأساسية أو ألغِه قبل الرجوع إلى اللائحة.", true);
            return;
        }
        if (EnsureProfileSaved())
        {
            IsEditorOpen = false;
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private async Task SaveProfileAsync(CancellationToken ct)
    {
        if (!HasTeacher)
        {
            Feedback("لم تُحمّل بيانات الأستاذ بعد.", true);
            return;
        }
        if (!IsEditable)
        {
            Feedback("هذه السنة الدراسية للقراءة فقط؛ لا يمكن حفظ بيانات الورقة الشخصية.", true);
            return;
        }
        if (!TryParseDouble(WeeklySupportHoursText, "ساعات الدعم", out double? support, out string? error))
        {
            Feedback(error!, true);
            return;
        }
        if (!TryParseDouble(WeeklyActivityHoursText, "ساعات الأنشطة", out double? activity, out error))
        {
            Feedback(error!, true);
            return;
        }
        if (!TryParseDouble(InspectionScoreText, "نقطة التفتيش", out double? inspection, out error))
        {
            Feedback(error!, true);
            return;
        }
        if (!TryParseDouble(AdministrativeScoreText, "النقطة الإدارية", out double? administrative, out error))
        {
            Feedback(error!, true);
            return;
        }
        if (!TryParseInt(ChildrenCountText, "عدد الأطفال", out int? children, out error))
        {
            Feedback(error!, true);
            return;
        }
        TeacherProfileDetailsData data = new()
        {
            Nationality = Nationality,
            SalaryScale = SalaryScale,
            InstitutionAppointmentDate = InstitutionAppointmentDate,
            LastAcademicQualificationType = LastAcademicQualificationType,
            LastAcademicQualificationTitle = LastAcademicQualificationTitle,
            LastAcademicQualificationSpecialty = LastAcademicQualificationSpecialty,
            LastAcademicQualificationInstitution = LastAcademicQualificationInstitution,
            LastAcademicQualificationYear = LastAcademicQualificationYear,
            LastProfessionalQualificationTitle = LastProfessionalQualificationTitle,
            LastProfessionalQualificationSpecialty = LastProfessionalQualificationSpecialty,
            LastProfessionalQualificationInstitution = LastProfessionalQualificationInstitution,
            LastProfessionalQualificationYear = LastProfessionalQualificationYear,
            InspectionScore = inspection,
            InspectionYear = InspectionYear,
            AdministrativeScore = administrative,
            ChildrenCount = children,
            SpouseWorksInMinistry = SpouseEmploymentOption switch
            {
                "yes" => true,
                "no" => false,
                _ => null,
            },
            SpousePpr = SpousePpr,
            WeeklySupportHours = support,
            WeeklyActivityHours = activity,
            SupportNote = SupportNote,
            ActivityNote = ActivityNote,
            ReferenceWeeklyHours = SelectedReferenceOption?.Hours,
            Notes = Notes,
        };
        TeacherProfileSaveResult result = await _profiles.SaveAsync(new TeacherProfileSaveRequest(
            TeacherId, SchoolYear, data,
            Qualifications.Select(q => q.ToEntry()).ToList(),
            ServiceHistory.Select(s => s.ToEntry()).ToList(),
            _profile?.UpdatedAt, _profile is null), ct).ConfigureAwait(true);
        if (!result.Succeeded)
        {
            Feedback(result.ErrorMessage ?? "تعذر حفظ بيانات الورقة الشخصية.", true);
            return;
        }
        _profile = result.Snapshot;
        if (await LoadAsync(TeacherId, SchoolYear, CycleCode, ct).ConfigureAwait(true))
        {
            Feedback("تم حفظ بيانات الورقة الشخصية.", false);
        }
    }
    private void AddQualification() =>
        Qualifications.Add(new TeacherQualificationRow(
            Pencil2.Domain.Teachers.TeacherQualification.AcademicKind, null, null, null, null));

    private void RemoveQualification(TeacherQualificationRow? row)
    {
        if (row is not null)
        {
            Qualifications.Remove(row);
        }
    }

    private void AddService() => ServiceHistory.Add(new TeacherPostingRow(null, null, null, null, null, null));

    private void RemoveService(TeacherPostingRow? row)
    {
        if (row is not null)
        {
            ServiceHistory.Remove(row);
        }
    }

    private async Task OpenEditorAsync(CancellationToken ct)
    {
        if (!EnsureProfileSaved())
        {
            return;
        }
        if (_editor is null || !CanEditCore)
        {
            Feedback("التعديل الأساسي غير متاح في هذه السنة أو لهذا الحساب.", true);
            return;
        }
        if (await _editor.BeginEditAsync(TeacherId, ct).ConfigureAwait(true))
        {
            IsEditorOpen = true;
        }
        else
        {
            Feedback(_editor.StatusMessage ?? "تعذر فتح نموذج التعديل.", true);
        }
    }

    private void CloseEditor() => IsEditorOpen = false;

    private void OnDetailDeleted(object? sender, int teacherId)
    {
        Feedback("تم حذف الأستاذ؛ سيتم الرجوع إلى اللائحة.", false);
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnDetailEditRequested(object? sender, int teacherId) => OpenEditorCommand.Execute(null);

    private void OnEditorSaved(object? sender, TeacherSavedEventArgs e)
    {
        IsEditorOpen = false;
        _reloadAfterEditorCommand.Execute(null);
    }

    private async Task ReloadAfterEditorAsync(CancellationToken ct)
    {
        IsEditorOpen = false;
        try
        {
            if (await LoadAsync(TeacherId, SchoolYear, CycleCode, ct).ConfigureAwait(true))
            {
                Feedback("تم حفظ التعديل الأساسي.", false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ReportError(ex);
        }
    }

    private void Feedback(string message, bool error)
    {
        StatusMessage = message;
        StatusIsError = error;
        _messages?.Toast(message, error ? MessageSeverity.Error : MessageSeverity.Success);
    }
    private async Task<TeacherDocumentSnapshot?> BuildSnapshotAsync(bool personalForm, CancellationToken ct)
    {
        if (!EnsureProfileSaved())
        {
            return null;
        }
        if (_data is null)
        {
            Feedback("لم تُحمّل بيانات الأستاذ بعد.", true);
            return null;
        }
        if (personalForm && !HasLessons)
        {
            Feedback(TimetableProblemMessage ?? "لا توجد حصص محفوظة لإصدار الورقة الشخصية.", true);
            return null;
        }
        if (personalForm && AssignmentProblemMessage is { } assignmentProblem)
        {
            Feedback(assignmentProblem, true);
            return null;
        }
        DocumentBrandingSnapshot? branding = null;
        if (_identity is not null)
        {
            SchoolIdentity identity = await _identity.GetAsync(ct).ConfigureAwait(true);
            branding = DocumentBrandingSnapshot.FromIdentity(identity, SchoolYear, ShowSeal);
        }
        TeacherDocumentOptions options = new(
            SelectedCardScopeOption?.Scope ?? TeacherCardScope.Comprehensive,
            CardIncludeContact, CardIncludeQualifications, CardIncludeFamily,
            CardIncludeService, CardIncludeTeaching);
        string context = personalForm
            ? "الورقة الشخصية — بيانات محفوظة"
            : $"بطاقة {(options.CardScope == TeacherCardScope.Concise ? "مختصرة" : "جامعة")} — {TeacherDocumentLabels.Cycle(CycleCode)}";
        TeacherDocumentSnapshot snapshot = new()
        {
            DocumentSchoolYear = SchoolYear,
            Cycle = CycleCode,
            Context = context,
            CapturedAt = _clock.GetLocalNow(),
            IsPersonalForm = personalForm,
            Teacher = TeacherDocumentSnapshot.CloneTeacher(_data.Teacher),
            Profile = TeacherDocumentSnapshot.CloneProfile(_profile),
            Affiliations = _detail?.AffiliationRows.Select(row => row.CycleCode).ToList() ?? [],
            TeachingRows = _data.TimetableSections.ToArray(),
            StructureRows = _data.Structure.ToArray(),
            Lessons = _data.Lessons.ToArray(),
            Workload = _data.Workload,
            Options = options,
            DataSourceNote = null,
            ShowSeal = ShowSeal,
            Branding = branding,
        };
        return snapshot.WithComputedInputSize();
    }

    private Task PreviewCardAsync(CancellationToken ct) => PreviewAsync(false, ct);

    private Task PreviewPersonalFormAsync(CancellationToken ct) => PreviewAsync(true, ct);

    private async Task PreviewAsync(bool personalForm, CancellationToken ct)
    {
        if (_documents is null)
        {
            Feedback("معاينة PDF غير متاحة في هذا التشغيل.", true);
            return;
        }
        TeacherDocumentSnapshot? snapshot = await BuildSnapshotAsync(personalForm, ct).ConfigureAwait(true);
        if (snapshot is null)
        {
            return;
        }
        var document = snapshot.ToPdfDocument();
        PreviewAdmission admission = await _documents.TryOpenPreviewAsync(
            new PdfPreviewRequest(snapshot.ToPdfMetadata(), document, snapshot.InputSize), ct)
            .ConfigureAwait(true);
        DocumentPreviewFeedback.NotifyIfClosing(admission, _messages, message =>
        {
            StatusMessage = message;
            StatusIsError = false;
        });
    }

    private Task PrintCardAsync(CancellationToken ct) => PrintAsync(false, ct);

    private Task PrintPersonalFormAsync(CancellationToken ct) => PrintAsync(true, ct);

    private async Task PrintAsync(bool personalForm, CancellationToken ct)
    {
        if (_printer is null)
        {
            Feedback("الطباعة غير متاحة في هذا التشغيل.", true);
            return;
        }
        TeacherDocumentSnapshot? snapshot = await BuildSnapshotAsync(personalForm, ct).ConfigureAwait(true);
        if (snapshot is null)
        {
            return;
        }
        if (personalForm)
        {
            await _printer.PrintPersonalFormAsync(snapshot, ct).ConfigureAwait(true);
        }
        else
        {
            await _printer.PrintCardAsync(snapshot, ct).ConfigureAwait(true);
        }
    }
    private static bool TryParseDouble(
        string? text, string label, out double? value, out string? error)
    {
        value = null;
        error = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }
        string normalized = text.Trim().Replace('٫', '.').Replace(',', '.');
        if (!double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed)
            || !double.IsFinite(parsed))
        {
            error = $"{label}: قيمة رقمية غير صالحة";
            return false;
        }
        value = parsed;
        return true;
    }

    private static bool TryParseInt(
        string? text, string label, out int? value, out string? error)
    {
        value = null;
        error = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }
        if (!int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
        {
            error = $"{label}: عدد صحيح مطلوب";
            return false;
        }
        value = parsed;
        return true;
    }

    private bool _workspaceDisposed;

    public override void Dispose()
    {
        if (_workspaceDisposed)
        {
            return;
        }
        _workspaceDisposed = true;
        if (_detail is not null)
        {
            _detail.Deleted -= OnDetailDeleted;
            _detail.EditRequested -= OnDetailEditRequested;
            _detail.PropertyChanged -= OnDetailPropertyChanged;
            _detail.Dispose();
        }
        if (_editor is not null)
        {
            _editor.Saved -= OnEditorSaved;
            _editor.Dispose();
        }
        base.Dispose();
    }
}
