// Student access codes card: desktop-local Massar workbook loading. Unlike
// the pipeline cards this card writes nothing to the database and calls no
// server endpoint: it reads Excel files on this machine and hands the entries
// to the access codes page through a one-time, session-scoped store.
using System.IO;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Pencil2.Application.Auth;
using Pencil2.Application.Students;
using Pencil2.App.Students;

namespace Pencil2.App.ImportCenter;

public sealed partial class ImportCenterViewModel
{
    private IStudentAccessWorkbook? _studentAccessWorkbook;
    private readonly StudentAccessCodesHandoffCoordinator _studentAccessHandoff = new();
    private bool _isStudentAccessContextual;
    private string _studentAccessStatusText = string.Empty;
    private string _studentAccessError = string.Empty;
    private string _studentAccessResultText = string.Empty;
    private bool _hasStudentAccessResult;

    private IAsyncRelayCommand _pickStudentAccessFilesCommand = null!;
    private IAsyncRelayCommand _pickStudentAccessFolderCommand = null!;
    private IAsyncRelayCommand<string[]> _loadStudentAccessFilesCommand = null!;
    private IAsyncRelayCommand _viewStudentAccessCodesCommand = null!;

    public ImportTypeCardViewModel? StudentAccessCodesCard =>
        Cards.FirstOrDefault(card => card.IsStudentAccessCodes);

    public bool IsStudentAccessCodesCard => SelectedCard?.IsStudentAccessCodes == true;

    /// <summary>Same gate as the access codes page header: page access only, no ImportWrite.</summary>
    public bool CanUseStudentAccessCodes => StudentAccessCodesAccess.CanUse(_actorProvider, _pilotSession);

    public string StudentAccessStatusText
    {
        get => _studentAccessStatusText;
        private set => SetProperty(ref _studentAccessStatusText, value);
    }

    public string StudentAccessError
    {
        get => _studentAccessError;
        private set => SetProperty(ref _studentAccessError, value);
    }

    public string StudentAccessResultText
    {
        get => _studentAccessResultText;
        private set => SetProperty(ref _studentAccessResultText, value);
    }

    public bool HasStudentAccessResult
    {
        get => _hasStudentAccessResult;
        private set
        {
            if (SetProperty(ref _hasStudentAccessResult, value))
            {
                _viewStudentAccessCodesCommand?.NotifyCanExecuteChanged();
            }
        }
    }

    public ICommand PickStudentAccessFilesCommand => _pickStudentAccessFilesCommand;
    public ICommand PickStudentAccessFolderCommand => _pickStudentAccessFolderCommand;
    public ICommand LoadStudentAccessFilesCommand => _loadStudentAccessFilesCommand;
    public ICommand ViewStudentAccessCodesCommand => _viewStudentAccessCodesCommand;

    private void InitializeStudentAccessCodesCommands()
    {
        _pickStudentAccessFilesCommand = GuardedCommand(PickStudentAccessFilesAsync, CanExecuteStudentAccessLoad);
        _pickStudentAccessFolderCommand = GuardedCommand(PickStudentAccessFolderAsync, CanExecuteStudentAccessLoad);
        _loadStudentAccessFilesCommand = GuardedCommand<string[]>(
            async (paths, ct) => { await LoadStudentAccessFilesAsync(paths, ct).ConfigureAwait(true); },
            paths => CanExecuteStudentAccessLoad() && paths is { Length: > 0 });
        _viewStudentAccessCodesCommand = GuardedCommand(ViewStudentAccessCodesAsync,
            () => !IsBusy && CanUseStudentAccessCodes && HasStudentAccessResult);
    }

    private bool CanExecuteStudentAccessLoad() =>
        !IsBusy && CanUseStudentAccessCodes && IsStudentAccessCodesCard && SelectedCard?.IsEnabled == true;

    private void NotifyStudentAccessCommands()
    {
        _pickStudentAccessFilesCommand?.NotifyCanExecuteChanged();
        _pickStudentAccessFolderCommand?.NotifyCanExecuteChanged();
        _loadStudentAccessFilesCommand?.NotifyCanExecuteChanged();
        _viewStudentAccessCodesCommand?.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// Refreshes access to local workbook loading independently of server import writes.
    /// </summary>
    private void RefreshStudentAccessCardState()
    {
        ImportTypeCardViewModel? card = StudentAccessCodesCard;
        if (card is null)
        {
            return;
        }

        card.IsVisible = CanUseStudentAccessCodes;
        if (!card.IsVisible)
        {
            card.IsEnabled = false;
            card.DisabledReason = LocalizeCardText(
                "Import_Card_StudentAccessCodes_Forbidden",
                "هذه البطاقة غير متاحة لحسابك الحالي.");
            return;
        }

        card.IsEnabled = _studentAccessWorkbook is not null;
        card.DisabledReason = card.IsEnabled ? null : "قارئ ملفات القن السري غير متاح في هذه الجلسة.";
    }

    internal string LocalizeCardText(string key, string fallback) =>
        _localizer.TryGetString(key, out string value) ? value : fallback;

    internal async Task<bool> LoadStudentAccessFilesAsync(IReadOnlyList<string> paths, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (!IsStudentAccessCodesCard)
        {
            return false;
        }

        if (_studentAccessWorkbook is null)
        {
            StudentAccessError = "قارئ ملفات القن السري غير متاح في هذه الجلسة.";
            return false;
        }

        if (!CanUseStudentAccessCodes)
        {
            StudentAccessError = "لا يملك حسابك الحالي صلاحية الوصول إلى بطاقة القن السري.";
            return false;
        }

        if (paths.Count == 0)
        {
            StudentAccessError = "لم يتم اختيار أي ملف.";
            return false;
        }

        StudentAccessError = string.Empty;
        StudentAccessStatusText = "جارٍ تحميل ملفات مسار…";
        try
        {
            StudentAccessCodesContextStamp? stamp = await CaptureStudentAccessStampAsync(ct).ConfigureAwait(true);
            if (stamp is null)
            {
                StudentAccessError = "تعذر التحقق من جلسة المستخدم الحالي. سجّل الدخول ثم أعد المحاولة.";
                StudentAccessStatusText = string.Empty;
                return false;
            }

            StudentAccessCodesViewModel.WorkbookLoadOutcome outcome =
                await StudentAccessCodesViewModel.ReadWorkbookEntriesAsync(_studentAccessWorkbook, paths, ct)
                    .ConfigureAwait(true);
            ct.ThrowIfCancellationRequested();
            if (!IsStudentAccessCodesCard || !CanUseStudentAccessCodes
                || !stamp.Matches(await CaptureStudentAccessStampAsync(ct).ConfigureAwait(true)))
            {
                ClearStudentAccessResultOnly();
                StudentAccessStatusText = string.Empty;
                StudentAccessError = "تغيّر سياق الجلسة. اختر ملفات القن السري من جديد.";
                return false;
            }

            if (outcome.Entries.Length == 0)
            {
                StudentAccessError = outcome.LastReadError
                    ?? "تعذرت قراءة بيانات التلاميذ. اختر ملف Excel الخاص بالأقنان السرية المصدّر من مسار.";
                StudentAccessStatusText = string.Empty;
                ClearStudentAccessResultOnly();
                return false;
            }

            string fileLabel = StudentAccessCodesViewModel.DescribeWorkbookFileLabel(paths, outcome.UnreadableCount);
            _studentAccessHandoff.Put(
                new StudentAccessCodesPayload(outcome.Entries, fileLabel, stamp));

            HasStudentAccessResult = true;
            StudentAccessResultText = $"تم تحميل {outcome.Entries.Length} تلميذًا. افتح صفحة القن السري لعرض اللوائح والبطاقات.";
            StudentAccessStatusText = outcome.UnreadableCount > 0
                ? $"تعذر استيراد {outcome.UnreadableCount} من {paths.Count} ملفات Excel."
                : "اكتمل التحميل.";
            if (StudentAccessCodesCard is { } card)
            {
                card.RecordCount = outcome.Entries.Length;
                card.DisplayText = null;
                card.RecordCountLabel = " تلميذ";
            }

            return true;
        }
        catch (OperationCanceledException)
        {
            ClearStudentAccessLoad();
            StudentAccessError = "أُلغي تحميل ملفات القن السري.";
            StudentAccessStatusText = string.Empty;
            throw;
        }
    }

    private async Task PickStudentAccessFilesAsync(CancellationToken ct)
    {
        var dialog = new OpenFileDialog
        {
            Title = "اختيار ملفات مسار",
            Filter = "Excel (*.xlsx;*.xls)|*.xlsx;*.xls",
            CheckFileExists = true,
            Multiselect = true,
        };
        if (dialog.ShowDialog() != true)
        {
            ClearStudentAccessResultOnly();
            StudentAccessError = string.Empty;
            StudentAccessStatusText = "تم إلغاء اختيار الملفات.";
            return;
        }

        await LoadStudentAccessFilesAsync(dialog.FileNames, ct).ConfigureAwait(true);
    }

    private async Task PickStudentAccessFolderAsync(CancellationToken ct)
    {
        var dialog = new OpenFolderDialog { Title = "اختيار مجلد ملفات الرموز السرية من مسار" };
        if (dialog.ShowDialog() != true)
        {
            ClearStudentAccessResultOnly();
            StudentAccessError = string.Empty;
            StudentAccessStatusText = "تم إلغاء اختيار المجلد.";
            return;
        }

        string[] files;
        try
        {
            files = StudentAccessCodesViewModel.EnumerateWorkbookFiles(dialog.FolderName);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            StudentAccessError = "تعذرت قراءة المجلد المحدد.";
            return;
        }

        if (files.Length == 0)
        {
            StudentAccessError = "لا توجد ملفات Excel في المجلد المحدد.";
            return;
        }

        await LoadStudentAccessFilesAsync(files, ct).ConfigureAwait(true);
    }

    private async Task ViewStudentAccessCodesAsync(CancellationToken ct)
    {
        if (_navigation is null || !HasStudentAccessResult || _studentAccessHandoff.CurrentId is not Guid handoffId)
        {
            return;
        }

        if (!CanUseStudentAccessCodes)
        {
            ClearStudentAccessLoad();
            StudentAccessError = "لا يملك حسابك الحالي صلاحية الوصول إلى صفحة القن السري.";
            return;
        }

        bool opened;
        if (IsContextualImport && _navigation.CanGoBack)
        {
            opened = await _navigation.GoBackAsync(ct).ConfigureAwait(true);
        }
        else
        {
            opened = await _navigation.NavigateAsync(
                StudentAccessCodesAccess.StudentAccessCodesPageId,
                new StudentAccessCodesNavigationRequest(handoffId), ct).ConfigureAwait(true);
        }

        if (!opened)
        {
            ClearStudentAccessLoad();
            StudentAccessError = "تعذر فتح صفحة القن السري. أعد تحميل الملفات ثم حاول مرة أخرى.";
        }
    }

    internal bool HandleStudentAccessFileDrop(string[] files)
    {
        if (!CanExecuteStudentAccessLoad())
        {
            return true;
        }

        string[] workbooks = files
            .Where(path => Path.GetExtension(path).ToLowerInvariant() is ".xlsx" or ".xls")
            .ToArray();
        if (workbooks.Length == 0)
        {
            StudentAccessError = "الملفات المسحوبة ليست ملفات Excel (.xlsx أو .xls).";
            return true;
        }

        _loadStudentAccessFilesCommand.Execute(workbooks);
        return true;
    }

    private async Task<StudentAccessCodesContextStamp?> CaptureStudentAccessStampAsync(CancellationToken ct)
    {
        ActorContext? actor = StudentAccessCodesAccess.CurrentOrNull(_actorProvider);
        if (actor is null)
        {
            return null;
        }

        CorrectionSessionStamp? sessionStamp = (_actorProvider as ICorrectionSession)?.CorrectionStamp;
        string? schoolYear = sessionStamp?.SelectedYear ?? await _schoolYearProvider.GetActiveAsync(ct).ConfigureAwait(true);
        return string.IsNullOrWhiteSpace(schoolYear) || string.IsNullOrWhiteSpace(actor.CycleCode)
            ? null
            : new StudentAccessCodesContextStamp(actor.UserId, actor.CycleCode, schoolYear.Trim(), sessionStamp);
    }

    private void ClearStudentAccessResultOnly()
    {
        _studentAccessHandoff.ClearPendingEntry();

        HasStudentAccessResult = false;
        StudentAccessResultText = string.Empty;
        if (StudentAccessCodesCard is { RecordCount: > 0 } card)
        {
            card.RecordCount = 0;
        }
    }

    private void ClearStudentAccessLoad()
    {
        ClearStudentAccessResultOnly();
        _studentAccessHandoff.Reset();
    }

    private void ResetStudentAccessContext()
    {
        ClearStudentAccessResultOnly();
        _studentAccessHandoff.Reset();
        _isStudentAccessContextual = false;
    }

    private void ClearStudentAccessHandoffOnDispose() => _studentAccessHandoff.Reset();
}
