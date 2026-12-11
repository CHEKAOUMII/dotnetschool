using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Errors;
using Pencil2.App.Services;
using Pencil2.Application.Auth;
using Pencil2.Application.Profile;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Profile;

namespace Pencil2.App.StudentProfile;

public sealed partial class StudentProfileViewModel
{
    public sealed record CorrectionTabOption(string Key, string Label);

    public IReadOnlyList<CorrectionTabOption> AvailableCorrectionTabs { get; } =
    [
        new("economic", "الجانب الاقتصادي"),
        new("social", "الجانب الاجتماعي"),
        new("health", "الجانب الصحي والنفسي"),
        new("followup", "المواظبة والتتبع الفردي"),
        new("guidance", "التوجيه الدراسي والمهني"),
    ];

    private string _selectedCorrectionTabKey = "economic";
    public string SelectedCorrectionTabKey
    {
        get => _selectedCorrectionTabKey;
        set => SetProperty(ref _selectedCorrectionTabKey, value);
    }

    private IMessageService? _messages;
    private ICorrectionSession? _correctionSession;
    private ICorrectionSessionEvents? _correctionSessionEvents;
    private CorrectionExecution? _corrections;
    private TimeProvider _clock = TimeProvider.System;
    private ProfileTabCorrectionEditorViewModel? _correctionEditor;
    private CancellationTokenSource? _correctionCancellation;
    private int _correctionGeneration;
    private bool _correctionDisposed;

    public ProfileTabCorrectionEditorViewModel? CorrectionEditor
    {
        get => _correctionEditor;
        private set
        {
            if (SetProperty(ref _correctionEditor, value))
            {
                OnPropertyChanged(nameof(HasCorrectionEditor));
            }
        }
    }

    public bool HasCorrectionEditor => _correctionEditor is not null;

    public IAsyncRelayCommand<object?> BeginHistoricalCorrectionCommand { get; private set; } = null!;

    public bool CanCorrectHistoricalTab
    {
        get
        {
            if (_correctionDisposed || _remoteProfile?.IsRemote == true || _corrections is null || _correctionSession is null || _messages is null
                || !HasProfile || Profile?.Student is null || Profile.Student.Id <= 0 || Profile.Student.Id > int.MaxValue || _invalidTabs.Count > 0)
            {
                return false;
            }
            try
            {
                ActorContext actor = _correctionSession.Current;
                string year = _loadedSchoolYear ?? SchoolYear;
                return CorrectionEligibility.CanCorrectHistoricalYear(
                        actor,
                        AcademicWriteIntent.ForYear(Capability.ProfileWrite, year),
                        _clock)
                    && actor.CycleCode == (_loadedCycle ?? actor.CycleCode)
                    && _correctionSession.CorrectionStamp.SelectedYear == year?.Trim();
            }
            catch (Exception ex) when (ex is AuthorizationException or ArgumentException)
            {
                return false;
            }
        }
    }

    private void InitializeCorrection(
        IMessageService? messages,
        ICorrectionSession? correctionSession,
        CorrectionExecution? corrections,
        TimeProvider? clock)
    {
        _messages = messages;
        _correctionSession = correctionSession;
        _corrections = corrections;
        _clock = clock ?? TimeProvider.System;
        _correctionSessionEvents = correctionSession as ICorrectionSessionEvents;
        if (_correctionSessionEvents is not null)
        {
            _correctionSessionEvents.ContextChanged += OnCorrectionContextChanged;
        }

        BeginHistoricalCorrectionCommand = GuardedCommand<object?>(
            (parameter, ct) => BeginHistoricalCorrectionAsync(parameter, ct),
            _ => CanCorrectHistoricalTab && !IsBusy);
    }

    private void RaiseCorrectionState()
    {
        if (_correctionDisposed)
        {
            return;
        }

        OnPropertyChanged(nameof(CanCorrectHistoricalTab));
        OnPropertyChanged(nameof(HasCorrectionEditor));
        BeginHistoricalCorrectionCommand?.NotifyCanExecuteChanged();
    }

    private void OnCorrectionContextChanged()
    {
        CancelCorrection();
        RaiseCorrectionState();
    }

    private sealed record CorrectionContext(
        long StudentId,
        string StudentCode,
        string SchoolYear,
        string Cycle,
        long ActorId,
        HashSet<string> Roles,
        CorrectionSessionStamp Stamp,
        int Generation);

    private bool IsCorrectionCurrent(CorrectionContext captured)
    {
        if (!CanCorrectHistoricalTab || _correctionGeneration != captured.Generation)
        {
            return false;
        }

        if (Profile?.Student is not { } student
            || student.Id != captured.StudentId
            || student.Code != captured.StudentCode
            || _loadedStudentCode != captured.StudentCode
            || (_loadedSchoolYear ?? SchoolYear) != captured.SchoolYear
            || (_loadedCycle ?? _actor.Current.CycleCode) != captured.Cycle)
        {
            return false;
        }

        ActorContext actor = _correctionSession!.Current;
        return actor.UserId == captured.ActorId
            && captured.Roles.SetEquals(actor.Roles)
            && _correctionSession.CorrectionStamp == captured.Stamp;
    }

    private async Task BeginHistoricalCorrectionAsync(object? parameter, CancellationToken ct)
    {
        if (!CanCorrectHistoricalTab || Profile?.Student is not { } student || student.Id <= 0 || student.Id > int.MaxValue)
        {
            return;
        }

        string tabKey = parameter as string ?? SelectedCorrectionTabKey ?? ConflictedTabKey ?? "economic";
        if (!ProfileTabs.IsKnownTab(tabKey))
        {
            tabKey = "economic";
        }
        SelectedCorrectionTabKey = tabKey;

        CancelCorrection();
        ActorContext actor = _correctionSession!.Current;
        var captured = new CorrectionContext(
            student.Id,
            student.Code,
            _loadedSchoolYear ?? SchoolYear,
            _loadedCycle ?? actor.CycleCode ?? string.Empty,
            actor.UserId,
            new HashSet<string>(actor.Roles, StringComparer.Ordinal),
            _correctionSession.CorrectionStamp,
            _correctionGeneration);

        _correctionCancellation = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        CancellationToken token = _correctionCancellation.Token;
        using IDisposable busy = BeginBusy();

        ProfileCorrectionSnapshot? snapshot = await _tabs.GetTabCorrectionSnapshotAsync(
            captured.StudentCode, captured.SchoolYear, captured.Cycle, tabKey, token).ConfigureAwait(true);

        if (!IsCorrectionCurrent(captured)
            || token.IsCancellationRequested
            || snapshot is null
            || snapshot.StudentId != captured.StudentId
            || snapshot.SchoolYear != captured.SchoolYear
            || snapshot.CycleCode != captured.Cycle
            || snapshot.StudentCode != captured.StudentCode)
        {
            CancelCorrection();
            StatusMessage = "تغيرت البيانات أو وجهة التصحيح؛ يرجى إعادة التحميل.";
            return;
        }

        CorrectionEditor = new ProfileTabCorrectionEditorViewModel(
            ErrorSink,
            snapshot,
            () => ConfirmHistoricalTabCorrectionAsync(captured, token),
            CancelCorrection);
        RaiseCorrectionState();
    }

    private async Task ConfirmHistoricalTabCorrectionAsync(CorrectionContext captured, CancellationToken ct)
    {
        ProfileTabCorrectionEditorViewModel? editor = CorrectionEditor;
        if (editor is null || !IsCorrectionCurrent(captured) || ct.IsCancellationRequested
            || editor.Snapshot.StudentId != captured.StudentId
            || Profile?.Student?.Id != captured.StudentId)
        {
            CancelCorrection();
            return;
        }

        try
        {
            ProfileCorrectionSnapshot snapshot = editor.Snapshot;
            string proposedRaw = editor.ProposedTab.ToJson();

            SaveTabResult sanitizeResult = ProfileTabSanitizer.Sanitize(snapshot.TabKey, proposedRaw, out string sanitizedProposed);
            if (!sanitizeResult.Ok)
            {
                StatusMessage = sanitizeResult.Error ?? "بيانات التبويب غير صالحة.";
                return;
            }

            ProfileTabSanitizer.Sanitize(snapshot.TabKey, snapshot.DataJson ?? "{}", out string sanitizedOld);
            if (snapshot.Exists && string.Equals(sanitizedOld, sanitizedProposed, StringComparison.Ordinal))
            {
                StatusMessage = "لا توجد تغييرات لتصحيحها.";
                return;
            }

            var request = new ProfileCorrectionRequest(
                snapshot.StudentId,
                snapshot.StudentCode,
                snapshot.SchoolYear,
                snapshot.CycleCode,
                snapshot.TabKey,
                snapshot.UpdatedAt,
                snapshot.StateHash,
                sanitizedProposed,
                string.Empty);

            ProfileCorrection.Validate(request);

            using PendingCorrection pending = _corrections!.Prepare(ProfileCorrection.For(request, captured.Cycle));

            string tabLabel = ProfileCorrection.GetTabLabel(snapshot.TabKey);
            var confirmRequest = new ConfirmRequest(
                "تأكيد تصحيح تبويب تاريخي",
                $"تصحيح تبويب {tabLabel} للتلميذ {snapshot.StudentName} ({snapshot.StudentCode})\nسنة البيانات: {snapshot.SchoolYear} | السلك: {captured.Cycle}\nالحالة: {editor.ExistingStatusText}",
                ConfirmType.Warning,
                Detail: $"التغييرات الميدانية المقترحة:\n{editor.DescribeChanges()}\n\nالآثار النظامية:\n• يقتصر هذا التعديل الاستثنائي على هذا التبويب فقط في سنة البيانات {snapshot.SchoolYear} (لا يتغير سوى هذا التبويب).\n• مؤشر الخطر وسجلات الإصدارات السابقة والتبويبات الأخرى تبقى دون أي تغيير.\n• البيانات الحساسة لا تُدرج في سجل التدقيق (يتضمن فقط تجزئات الحالة وبيانات العملية).\n• يتطلب التصحيح توثيق سبب معتمد وصلاحية إعادة فتح السنة.",
                ConfirmText: "تأكيد التصحيح",
                RequireInput: true,
                InputPlaceholder: "سبب التصحيح مطلوب (إلزامي)");

            ConfirmResult answer = await _messages!.ConfirmAsync(confirmRequest, ct).ConfigureAwait(true);
            if (!answer.Confirmed)
            {
                CancelCorrection();
                return;
            }

            if (string.IsNullOrWhiteSpace(answer.Input))
            {
                StatusMessage = "سبب التصحيح مطلوب.";
                return;
            }

            if (!IsCorrectionCurrent(captured)
                || ct.IsCancellationRequested
                || !ReferenceEquals(editor, CorrectionEditor)
                || editor.ProposedTab.ToJson() != proposedRaw)
            {
                CancelCorrection();
                StatusMessage = "تغير سياق التصحيح أو قيمه أثناء التأكيد؛ يرجى إعادة المحاولة.";
                return;
            }

            using IDisposable busy = BeginBusy();
            using ConfirmedCorrection confirmed = pending.Confirm(answer.Input);
            await confirmed.ExecuteAsync(token => _tabs.CorrectHistoricalTabAsync(
                request with { Reason = answer.Input.Trim() }, token), ct).ConfigureAwait(true);

            if (IsCorrectionCurrent(captured) && Profile?.Student?.Id == captured.StudentId)
            {
                await ReloadTabAsync(snapshot.TabKey, CancellationToken.None).ConfigureAwait(true);
                CancelCorrection();
                StatusMessage = "تم تصحيح التبويب وحفظ سبب التصحيح.";
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            StatusMessage = "أُلغي التصحيح بسبب تغيير وجهة العمل أو إلغاء العملية.";
        }
        catch (BusinessRuleException ex) when (ex.Code == "CONCURRENT_CHANGE")
        {
            StatusMessage = "تم تعديل هذا التبويب في جلسة أخرى؛ يرجى إعادة التحميل.";
        }
        catch (Exception ex)
        {
            UserError err = DescribeError(ex);
            if (err.Kind != ErrorKind.Cancelled)
            {
                StatusMessage = err.Message;
            }
        }
    }

    private void CancelCorrection()
    {
        _correctionGeneration++;
        _correctionCancellation?.Cancel();
        _correctionCancellation?.Dispose();
        _correctionCancellation = null;
        CorrectionEditor = null;
        RaiseCorrectionState();
    }

    private void DisposeCorrection()
    {
        _correctionDisposed = true;
        if (_correctionSessionEvents is not null)
        {
            _correctionSessionEvents.ContextChanged -= OnCorrectionContextChanged;
        }
        CancelCorrection();
    }
}
