// Save/edit, return navigation, and document actions for the teacher profile page.
using System.Globalization;
using Pencil2.App.Common.Documents;
using Pencil2.App.Teachers.Documents;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.SettingsMin;
using Pencil2.App.Services;
using Pencil2.Application.Teachers;

namespace Pencil2.App.Teachers;

public sealed partial class TeacherWorkspaceViewModel
{
    private void RequestReturnToList()
    {
        if (IsEditorOpen)
        {
            return;
        }
        CancelPendingEditorOpen();
        if (_editor?.IsDirty == true)
        {
            ReportFailure("احفظ تعديل البيانات الأساسية أو ألغِه قبل الرجوع إلى اللائحة.");
            return;
        }
        if (EnsureProfileSaved())
        {
            _isEditorHostActive = false;
            CloseCommand.NotifyCanExecuteChanged();
            OpenEditorCommand.NotifyCanExecuteChanged();
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private bool CanCloseWorkspace() =>
        _isEditorHostActive
        && !IsEditorOpen
        && (!IsBusy || _editorOpenCancellation is not null);

    private void CancelPendingEditorOpen()
    {
        CancellationTokenSource? pending = _editorOpenCancellation;
        _editorOpenGeneration++;
        _editorOpenCancellation = null;
        pending?.Cancel();
        if (pending is not null)
        {
            _editor?.Cancel();
            CloseCommand.NotifyCanExecuteChanged();
        }
    }

    private async Task SaveProfileAsync(CancellationToken ct)
    {
        if (!HasTeacher)
        {
            ReportFailure("لم تُحمّل بيانات الأستاذ بعد.");
            return;
        }
        if (!IsEditable)
        {
            ReportFailure("هذه السنة الدراسية للقراءة فقط؛ لا يمكن حفظ بيانات الورقة الشخصية.");
            return;
        }
        if (!TryBuildProfileDetails(out TeacherProfileDetailsData? data, out string? error))
        {
            ReportFailure(error!);
            return;
        }

        TeacherProfileSaveResult result = await _profiles.SaveAsync(new TeacherProfileSaveRequest(
            TeacherId, SchoolYear, data!,
            Qualifications.Select(q => q.ToEntry()).ToList(),
            ServiceHistory.Select(s => s.ToEntry()).ToList(),
            _profile?.UpdatedAt, _profile is null), ct).ConfigureAwait(true);
        if (!result.Succeeded)
        {
            ReportFailure(result.ErrorMessage ?? "تعذر حفظ بيانات الورقة الشخصية.");
            return;
        }
        _profile = result.Snapshot;
        if (await LoadAsync(TeacherId, SchoolYear, CycleCode, ct).ConfigureAwait(true))
        {
            ReportSuccess("تم حفظ بيانات الورقة الشخصية.");
        }
    }

    private bool TryBuildProfileDetails(out TeacherProfileDetailsData? data, out string? error)
    {
        data = null;
        if (!TryParseDouble(WeeklySupportHoursText, "ساعات الدعم", out double? support, out error)
            || !TryParseDouble(WeeklyActivityHoursText, "ساعات الأنشطة", out double? activity, out error)
            || !TryParseDouble(InspectionScoreText, "نقطة التفتيش", out double? inspection, out error)
            || !TryParseDouble(AdministrativeScoreText, "النقطة الإدارية", out double? administrative, out error)
            || !TryParseInt(ChildrenCountText, "عدد الأطفال", out int? children, out error))
        {
            return false;
        }

        data = new TeacherProfileDetailsData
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
        return true;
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
        if (_editor is null || !_isEditorHostActive || !HasTeacher || IsEditorOpen)
        {
            ReportFailure("التعديل الأساسي غير متاح في هذه السنة أو لهذا الحساب.");
            return;
        }

        int teacherId = TeacherId;
        string year = SchoolYear;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        CancelPendingEditorOpen();
        int generation = ++_editorOpenGeneration;
        _editorOpenCancellation = cancellation;
        CloseCommand.NotifyCanExecuteChanged();
        try
        {
            bool loaded = await _editor
                .BeginEditAsync(teacherId, cancellation.Token)
                .ConfigureAwait(true);
            cancellation.Token.ThrowIfCancellationRequested();
            if (generation != _editorOpenGeneration
                || !ReferenceEquals(_editorOpenCancellation, cancellation)
                || !_isEditorHostActive
                || !HasTeacher
                || teacherId != TeacherId
                || !string.Equals(year, SchoolYear, StringComparison.Ordinal))
            {
                return;
            }

            if (loaded)
            {
                IsEditorOpen = true;
            }
            else
            {
                ReportFailure(_editor.StatusMessage ?? "تعذر فتح نموذج التعديل.");
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (ReferenceEquals(_editorOpenCancellation, cancellation))
            {
                _editorOpenCancellation = null;
                CloseCommand.NotifyCanExecuteChanged();
            }
        }
    }

    private void CloseEditor()
    {
        CancelPendingEditorOpen();
        if (IsEditorOpen && _editor?.CloseCommand.CanExecute(null) == true)
        {
            _editor.CloseCommand.Execute(null);
        }
    }

    private void OnDetailDeleted(object? sender, int teacherId)
    {
        ReportSuccess("تم حذف الأستاذ؛ سيتم الرجوع إلى اللائحة.");
        CancelPendingEditorOpen();
        _isEditorHostActive = false;
        IsEditorOpen = false;
        CloseCommand.NotifyCanExecuteChanged();
        OpenEditorCommand.NotifyCanExecuteChanged();
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnDetailEditRequested(object? sender, int teacherId) => OpenEditorCommand.Execute(null);

    private void OnEditorSaved(object? sender, TeacherSavedEventArgs e)
    {
        IsEditorOpen = false;
        _reloadAfterEditorCommand.Execute(null);
    }

    private void OnEditorCloseRequested(object? sender, EventArgs e) => IsEditorOpen = false;

    private async Task ReloadAfterEditorAsync(CancellationToken ct)
    {
        if (await LoadAsync(TeacherId, SchoolYear, CycleCode, ct).ConfigureAwait(true))
        {
            ReportSuccess("تم حفظ التعديل الأساسي.");
        }
    }

    private void ReportSuccess(string message)
    {
        StatusMessage = message;
        StatusIsError = false;
        _messages?.Toast(message, MessageSeverity.Success);
    }

    private void ReportFailure(string message)
    {
        StatusMessage = message;
        StatusIsError = true;
        _messages?.Toast(message, MessageSeverity.Error);
    }

    private bool EnsureDocumentSourceLoaded()
    {
        if (!EnsureProfileSaved())
        {
            return false;
        }
        if (_data is null)
        {
            ReportFailure("لم تُحمّل بيانات الأستاذ بعد.");
            return false;
        }

        return true;
    }

    private TeacherDocumentOptions CurrentDocumentOptions() =>
        new(
            SelectedCardScopeOption?.Scope ?? TeacherCardScope.Comprehensive,
            CardIncludeContact, CardIncludeQualifications, CardIncludeFamily,
            CardIncludeService, CardIncludeTeaching);

    private async Task<TeacherDocumentSnapshot?> BuildCardSnapshotAsync(CancellationToken ct)
    {
        if (!EnsureDocumentSourceLoaded())
        {
            return null;
        }

        TeacherDocumentOptions options = CurrentDocumentOptions();
        string context = $"بطاقة {(options.CardScope == TeacherCardScope.Concise ? "مختصرة" : "جامعة")} — {TeacherDocumentLabels.Cycle(CycleCode)}";
        return await CreateDocumentSnapshotAsync(isPersonalForm: false, context, options, ct).ConfigureAwait(true);
    }

    private async Task<TeacherDocumentSnapshot?> BuildPersonalFormSnapshotAsync(CancellationToken ct)
    {
        if (!EnsureDocumentSourceLoaded())
        {
            return null;
        }
        if (!HasLessons)
        {
            ReportFailure(TimetableProblemMessage ?? "لا توجد حصص محفوظة لإصدار الورقة الشخصية.");
            return null;
        }
        if (AssignmentProblemMessage is { } assignmentProblem)
        {
            ReportFailure(assignmentProblem);
            return null;
        }

        return await CreateDocumentSnapshotAsync(
            isPersonalForm: true,
            "الورقة الشخصية — بيانات محفوظة",
            CurrentDocumentOptions(),
            ct).ConfigureAwait(true);
    }

    private async Task<TeacherDocumentSnapshot> CreateDocumentSnapshotAsync(
        bool isPersonalForm, string context, TeacherDocumentOptions options, CancellationToken ct)
    {
        DocumentBrandingSnapshot? branding = null;
        if (_identity is not null)
        {
            SchoolIdentity identity = await _identity.GetAsync(ct).ConfigureAwait(true);
            branding = DocumentBrandingSnapshot.FromIdentity(identity, SchoolYear, ShowSeal);
        }
        TeacherDocumentSnapshot snapshot = new()
        {
            DocumentSchoolYear = SchoolYear,
            Cycle = CycleCode,
            Context = context,
            CapturedAt = _clock.GetLocalNow(),
            IsPersonalForm = isPersonalForm,
            Teacher = TeacherDocumentSnapshot.CloneTeacher(_data!.Teacher),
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

    private bool EnsurePreviewAvailable()
    {
        if (_documents is not null)
        {
            return true;
        }

        ReportFailure("معاينة PDF غير متاحة في هذا التشغيل.");
        return false;
    }

    private bool EnsurePrinterAvailable()
    {
        if (_printer is not null)
        {
            return true;
        }

        ReportFailure("الطباعة غير متاحة في هذا التشغيل.");
        return false;
    }

    private async Task PreviewCardAsync(CancellationToken ct)
    {
        if (!EnsurePreviewAvailable())
        {
            return;
        }

        TeacherDocumentSnapshot? snapshot = await BuildCardSnapshotAsync(ct).ConfigureAwait(true);
        await OpenPreviewAsync(snapshot, ct).ConfigureAwait(true);
    }

    private async Task PreviewPersonalFormAsync(CancellationToken ct)
    {
        if (!EnsurePreviewAvailable())
        {
            return;
        }

        TeacherDocumentSnapshot? snapshot = await BuildPersonalFormSnapshotAsync(ct).ConfigureAwait(true);
        await OpenPreviewAsync(snapshot, ct).ConfigureAwait(true);
    }

    private async Task OpenPreviewAsync(TeacherDocumentSnapshot? snapshot, CancellationToken ct)
    {
        if (snapshot is null)
        {
            return;
        }
        var document = snapshot.ToPdfDocument();
        PreviewAdmission admission = await _documents!.TryOpenPreviewAsync(
            new PdfPreviewRequest(snapshot.ToPdfMetadata(), document, snapshot.InputSize), ct)
            .ConfigureAwait(true);
        DocumentPreviewFeedback.NotifyIfClosing(admission, _messages, message =>
        {
            StatusMessage = message;
            StatusIsError = false;
        });
    }

    private async Task PrintCardAsync(CancellationToken ct)
    {
        if (!EnsurePrinterAvailable())
        {
            return;
        }

        if (await BuildCardSnapshotAsync(ct).ConfigureAwait(true) is { } snapshot)
        {
            await _printer!.PrintCardAsync(snapshot, ct).ConfigureAwait(true);
        }
    }

    private async Task PrintPersonalFormAsync(CancellationToken ct)
    {
        if (!EnsurePrinterAvailable())
        {
            return;
        }

        if (await BuildPersonalFormSnapshotAsync(ct).ConfigureAwait(true) is { } snapshot)
        {
            await _printer!.PrintPersonalFormAsync(snapshot, ct).ConfigureAwait(true);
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
        string normalized = ImportNormalizer.ToLatinDigits(text).Trim().Replace('٫', '.').Replace(',', '.');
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
        string normalized = ImportNormalizer.ToLatinDigits(text).Trim();
        if (!int.TryParse(normalized, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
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
        CancelPendingEditorOpen();
        _isEditorHostActive = false;
        IsEditorOpen = false;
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
            _editor.CloseRequested -= OnEditorCloseRequested;
            _editor.PropertyChanged -= OnEditorPropertyChanged;
            _editor.Dispose();
        }
        base.Dispose();
    }
}
