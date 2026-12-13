using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Absences;
using Pencil2.App.Absences.Documents;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Common.Session;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Students;
using Pencil2.Contracts;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Common;

namespace Pencil2.App.Correspondence;

/// <summary>
/// Absentee correspondence workspace. It derives recipients from annual absence
/// totals, keeps the existing letter history, and produces a printable batch.
/// </summary>
public sealed class CorrespondenceViewModel : PageViewModel, IPageActivation
{
    public static readonly IReadOnlyList<CorrespondenceOption<AbsenteeMetric>> Metrics =
    [
        new(AbsenteeMetric.Total, "مجموع الغياب"),
        new(AbsenteeMetric.Unjustified, "الغياب غير المبرر"),
        new(AbsenteeMetric.Justified, "الغياب المبرر"),
    ];

    public static readonly IReadOnlyList<CorrespondenceOption<string>> LetterTypes =
    [
        new(AbsenceCorrespondenceTypes.Convocation, "استدعاء ولي الأمر"),
        new(AbsenceCorrespondenceTypes.Reminder, "تنبيه بشأن الغياب"),
    ];

    private static readonly StringComparer ArabicComparer =
        StringComparer.Create(CultureInfo.GetCultureInfo("ar-MA"), ignoreCase: true);

    private readonly CorrespondenceService? _service;
    private readonly AbsenceService? _absences;
    private readonly IStudentRepository? _students;
    private readonly ISchoolYearProvider? _schoolYears;
    private readonly ICycleProvider? _cycles;
    private readonly IAbsenceDocumentOutput? _documents;
    private readonly IAcademicWriteGuard? _writeGuard;
    private readonly PilotSessionState? _pilotSession;
    private readonly PilotCorrespondenceReader? _ownedPilotReader;
    private readonly ICorrespondencePilotReader? _pilotReader;
    private readonly string _cycleCode;
    private readonly TimeProvider _clock;

    private IReadOnlyList<StudentAbsenceSummaryDto> _summaries = [];
    private IReadOnlyList<(string Section, string? Level)> _sectionCatalog = [];
    private readonly HashSet<string> _selectedCodes = new(StringComparer.Ordinal);

    private string _schoolYear = string.Empty;
    private string _cycle = string.Empty;
    private string _level = AbsenceSectionOptions.AllLevels;
    private string? _section = AbsenceSectionOptions.AllSections;
    private AbsenteeMetric _metric = AbsenteeMetric.Unjustified;
    private string _minimumHoursText = "4";
    private string? _minimumHoursError;
    private string _letterType = AbsenceCorrespondenceTypes.Convocation;
    private DateOnly _letterDate;
    private bool _showSeal;
    private bool _isReadOnly;
    private string? _readOnlyReason;
    private bool _isHistoryExpanded;
    private IReadOnlyList<CorrespondenceLetterDto> _letters = [];
    private string? _statusMessage;
    private string? _pilotWriteToken;
    private string? _pilotPrintFingerprint;
    private IReadOnlyList<long>? _pilotPrintIds;
    private bool _pilotPrintAccepted;
    private bool _pilotPrintUnconfirmed;
    private int _mutationGate;

    public CorrespondenceViewModel(
        CorrespondenceService service,
        ICommandErrorSink errors,
        ISchoolYearProvider? schoolYears = null,
        AbsenceService? absences = null,
        IStudentRepository? students = null,
        IAbsenceDocumentOutput? documents = null,
        ICycleProvider? cycles = null,
        [CycleCode] string cycleCode = "",
        TimeProvider? clock = null,
        IAcademicWriteGuard? writeGuard = null,
        PilotSessionState? pilotSession = null,
        ICorrespondencePilotReader? pilotReader = null)
        : base(errors)
    {
        _pilotSession = pilotSession;
        if (pilotReader is not null)
        {
            _pilotReader = pilotReader;
        }
        else if (pilotSession is { IsPilotMode: true })
        {
            _ownedPilotReader = new PilotCorrespondenceReader(pilotSession);
            _pilotReader = _ownedPilotReader;
        }

        if (!IsPilotMode)
        {
            ArgumentNullException.ThrowIfNull(service);
        }

        _service = service;
        _absences = absences;
        _students = students;
        _schoolYears = schoolYears;
        _cycles = cycles;
        _documents = documents;
        _writeGuard = writeGuard;
        _cycleCode = cycleCode;
        _clock = clock ?? TimeProvider.System;
        _letterDate = DateOnly.FromDateTime(_clock.GetLocalNow().DateTime);
        _isHistoryExpanded = IsPilotMode;

        RefreshCommand = GuardedCommand(RefreshAsync);
        SaveCommand = GuardedCommand<CorrespondenceLetter>(
            (letter, ct) => SaveAsync(letter!, ct),
            _ => !IsPilotWriteBlocked && !IsReadOnly && !IsBusy);
        MarkPrintedCommand = GuardedCommand<long>(
            (id, ct) => MarkPrintedAsync(id, ct),
            _ => !IsPilotWriteBlocked && !IsReadOnly && !IsBusy);
        PreviewCommand = GuardedCommand(PreviewAsync, () => !IsPilotWriteBlocked && !IsBusy && CanOutput);
        PrintCommand = GuardedCommand(PrintAsync, () => !IsPilotWriteBlocked && !IsBusy && !IsReadOnly && CanOutput);
        ClearFiltersCommand = GuardedSyncCommand(ClearFilters, () => HasActiveFilters);
        PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(IsBusy))
            {
                RaiseCommandStates();
            }
        };
        UpdateReadOnlyState();
    }

    public bool IsPilotMode => _pilotReader is not null || _pilotSession is { IsPilotMode: true };

    private bool IsPilotWriteBlocked => IsPilotMode && _pilotReader?.SupportsWrites != true;

    public bool IsHistoryExpanded
    {
        get => _isHistoryExpanded;
        set => SetProperty(ref _isHistoryExpanded, value);
    }

    public IAsyncRelayCommand RefreshCommand { get; }
    public IAsyncRelayCommand<CorrespondenceLetter> SaveCommand { get; }
    public IAsyncRelayCommand<long> MarkPrintedCommand { get; }
    public IAsyncRelayCommand PreviewCommand { get; }
    public IAsyncRelayCommand PrintCommand { get; }
    public IRelayCommand ClearFiltersCommand { get; }

    public ObservableCollection<string> Levels { get; } = [];
    public ObservableCollection<string> Sections { get; } = [];
    public ObservableCollection<AbsenteeCandidateRow> Candidates { get; } = [];

    public async Task ActivateAsync(CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();
        if (_schoolYears is not null)
        {
            string? year = await _schoolYears.GetActiveAsync(ct).ConfigureAwait(true);
            if (!string.IsNullOrWhiteSpace(year))
            {
                SchoolYear = year;
            }
        }
        Cycle = _cycles is null
            ? _cycleCode
            : await _cycles.GetActiveAsync(ct).ConfigureAwait(true) ?? _cycleCode;

        if (string.IsNullOrWhiteSpace(SchoolYear))
        {
            StatusMessage = "السنة الدراسية غير محددة";
            return;
        }

        await RefreshAsync(ct).ConfigureAwait(true);
    }

    public string SchoolYear
    {
        get => _schoolYear;
        set
        {
            if (SetProperty(ref _schoolYear, value ?? string.Empty))
            {
                if (IsPilotMode)
                {
                    Letters = [];
                }
                UpdateReadOnlyState();
                OnPropertyChanged(nameof(SchoolYearBadge));
                RaiseCommandStates();
            }
        }
    }

    public string Cycle
    {
        get => _cycle;
        private set => SetProperty(ref _cycle, value ?? string.Empty);
    }

    public bool IsReadOnly
    {
        get => _isReadOnly;
        private set
        {
            if (SetProperty(ref _isReadOnly, value))
            {
                RaiseCommandStates();
            }
        }
    }

    public string? ReadOnlyReason
    {
        get => _readOnlyReason;
        private set => SetProperty(ref _readOnlyReason, value);
    }

    public string SchoolYearBadge => SchoolYear.Length == 0
        ? string.Empty
        : $"سنة البيانات: {SchoolYear}";

    public string Level
    {
        get => _level;
        set
        {
            if (SetProperty(ref _level, value ?? AbsenceSectionOptions.AllLevels))
            {
                Section = AbsenceSectionOptions.AllSections;
                PopulateSections();
                RebuildCandidates();
                NotifyFilterStateChanged();
            }
        }
    }

    public string? Section
    {
        get => _section;
        set
        {
            string normalized = string.IsNullOrWhiteSpace(value)
                ? AbsenceSectionOptions.AllSections
                : value;
            if (SetProperty(ref _section, normalized))
            {
                RebuildCandidates();
                NotifyFilterStateChanged();
            }
        }
    }

    public AbsenteeMetric Metric
    {
        get => _metric;
        set
        {
            if (SetProperty(ref _metric, value))
            {
                RebuildCandidates();
                NotifyFilterStateChanged();
            }
        }
    }

    public string MinimumHoursText
    {
        get => _minimumHoursText;
        set
        {
            if (SetProperty(ref _minimumHoursText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(MinimumHours));
                MinimumHoursError = MinimumHours.HasValue
                    ? null
                    : "أدخل عدداً موجباً من الساعات.";
                RebuildCandidates();
                NotifyFilterStateChanged();
            }
        }
    }

    public double? MinimumHours =>
        double.TryParse(
            MinimumHoursText,
            NumberStyles.Number,
            CultureInfo.CurrentCulture,
            out double hours)
        && double.IsFinite(hours)
        && hours >= 0
            ? hours
            : null;

    public string? MinimumHoursError
    {
        get => _minimumHoursError;
        private set => SetProperty(ref _minimumHoursError, value);
    }

    public string LetterType
    {
        get => _letterType;
        set
        {
            if (SetProperty(
                ref _letterType,
                string.IsNullOrWhiteSpace(value) ? AbsenceCorrespondenceTypes.Convocation : value.Trim()))
            {
                RaiseCommandStates();
            }
        }
    }

    public DateTime? LetterDateValue
    {
        get => _letterDate.ToDateTime(TimeOnly.MinValue);
        set
        {
            if (value is not null)
            {
                DateOnly next = DateOnly.FromDateTime(value.Value);
                if (SetProperty(ref _letterDate, next, nameof(LetterDate)))
                {
                    OnPropertyChanged();
                    RaiseCommandStates();
                }
            }
        }
    }

    public DateOnly LetterDate
    {
        get => _letterDate;
        private set
        {
            if (SetProperty(ref _letterDate, value))
            {
                OnPropertyChanged(nameof(LetterDateValue));
                RaiseCommandStates();
            }
        }
    }

    public bool ShowSeal
    {
        get => _showSeal;
        set => SetProperty(ref _showSeal, value);
    }

    public IReadOnlyList<CorrespondenceLetterDto> Letters
    {
        get => _letters;
        private set
        {
            if (SetProperty(ref _letters, value))
            {
                OnPropertyChanged(nameof(IsEmpty));
                OnPropertyChanged(nameof(HistoryCount));
            }
        }
    }

    public int HistoryCount => Letters.Count;
    public bool IsEmpty => Letters.Count == 0 && Candidates.Count == 0;
    public bool AreCandidatesEmpty => Candidates.Count == 0;
    public bool HasAnyAbsenceData => _summaries.Count > 0;
    public bool HasActiveFilters =>
        !string.Equals(Level, AbsenceSectionOptions.AllLevels, StringComparison.Ordinal)
        || (!string.IsNullOrWhiteSpace(Section)
            && !string.Equals(Section, AbsenceSectionOptions.AllSections, StringComparison.Ordinal))
        || Metric != AbsenteeMetric.Unjustified
        || !string.Equals(MinimumHoursText, "4", StringComparison.Ordinal);
    public bool ShowEmptyClearFilters => HasAnyAbsenceData && HasActiveFilters;
    public int SelectedCandidateCount => Candidates.Count(row => row.IsSelected);
    public bool HasSelectedCandidates => SelectedCandidateCount > 0;
    public bool CanOutput => !IsPilotWriteBlocked
        && _documents is not null
        && MinimumHours.HasValue
        && HasSelectedCandidates
        && SchoolYear.Length > 0;

    public bool? AllCandidatesSelected
    {
        get
        {
            int selected = SelectedCandidateCount;
            return selected == 0
                ? false
                : selected == Candidates.Count
                    ? true
                    : null;
        }
        set
        {
            if (value is null)
            {
                return;
            }

            bool selected = value.Value;
            _selectedCodes.Clear();
            foreach (AbsenteeCandidateRow candidate in Candidates)
            {
                candidate.SetSelectedSilently(selected);
                if (selected)
                {
                    _selectedCodes.Add(candidate.StudentCode);
                }
            }
            OnSelectionChanged();
        }
    }

    public string CandidateSummary => Candidates.Count == 0
        ? "لا يوجد تلاميذ يحققون عتبة الغياب الحالية."
        : $"المترشحون للمراسلة: {Candidates.Count} — المحددون: {SelectedCandidateCount}";

    public string? StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public async Task RefreshAsync(CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();
        using CancellationTokenSource linked =
            CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        CancellationToken token = linked.Token;

        if (IsPilotMode)
        {
            if (_pilotReader is null)
            {
                throw new InvalidOperationException("Pilot correspondence reader is not configured.");
            }

            try
            {
                CorrespondenceListResponse response = await _pilotReader
                    .ListLettersAsync(SchoolYear, token)
                    .ConfigureAwait(true);
                token.ThrowIfCancellationRequested();

                Letters = response.Letters
                    .Select(item => new CorrespondenceLetterDto(
                        item.Id,
                        StudentId: null,
                        item.StudentCode,
                        item.FullName,
                        item.Section,
                        item.LetterType,
                        item.LetterDate,
                        item.TotalHours,
                        response.SchoolYear,
                        response.CycleCode,
                        item.Printed))
                    .ToList();
                _summaries = response.Summaries ?? [];
                _sectionCatalog = (response.SectionCatalog ?? [])
                    .Select(s => (s.Section, string.IsNullOrWhiteSpace(s.Level) ? (string?)null : s.Level))
                    .ToArray();
            }
            catch
            {
                Letters = [];
                _summaries = [];
                _sectionCatalog = [];
                throw;
            }
        }
        else
        {
            Letters = await _service!.ListByYearAsync(SchoolYear, token).ConfigureAwait(true);
            token.ThrowIfCancellationRequested();

            if (_absences is not null)
            {
                _summaries = await _absences.GetSummaryByStudentAsync(SchoolYear, token)
                    .ConfigureAwait(true);
            }
            else
            {
                _summaries = [];
            }

            if (_students is not null && !string.IsNullOrWhiteSpace(Cycle))
            {
                _sectionCatalog = await _students
                    .ListSectionLevelsAsync(SchoolYear, Cycle, token)
                    .ConfigureAwait(true);
            }
            else
            {
                _sectionCatalog = [];
            }
        }

        token.ThrowIfCancellationRequested();
        PopulateLevels();
        PopulateSections();
        RebuildCandidates();
        UpdateReadOnlyState();
        NotifyFilterStateChanged();
        OnPropertyChanged(nameof(HasAnyAbsenceData));
        OnPropertyChanged(nameof(ShowEmptyClearFilters));
        OnPropertyChanged(nameof(SchoolYearBadge));
    }

    public async Task<long> SaveAsync(
        CorrespondenceLetter letter,
        CancellationToken ct = default)
    {
        if (IsPilotWriteBlocked)
        {
            throw UnsupportedPilotWrite();
        }

        if (!TryEnterMutation())
        {
            return 0;
        }

        try
        {
            using IDisposable busy = BeginBusy();
            letter.SchoolYear = SchoolYear;
            long id;
            if (IsPilotMode && _pilotReader is not null)
            {
                AdoptPilotWriteToken();
                try
                {
                    id = await _pilotReader.SaveLetterAsync(letter, ct).ConfigureAwait(true);
                }
                catch (BusinessRuleException ex) when (ex.Code == "OPERATION_UNCONFIRMED")
                {
                    StatusMessage = ex.Message;
                    throw;
                }
                catch (Exception ex) when (PilotIdempotentOperationRunner.IsUnresolvedOutcome(ex, ct.IsCancellationRequested))
                {
                    StatusMessage = "لم يتأكد حفظ المراسلة. أعد المحاولة بنفس البيانات.";
                    throw;
                }

                StatusMessage = "تم حفظ المراسلة";
                await RefreshAsync(ct).ConfigureAwait(true);
            }
            else
            {
                id = await _service!.SaveAsync(letter, ct).ConfigureAwait(true);
                StatusMessage = "تم حفظ المراسلة";
                Letters = await _service.ListByYearAsync(SchoolYear, ct).ConfigureAwait(true);
            }

            return id;
        }
        finally
        {
            ExitMutation();
        }
    }

    public async Task MarkPrintedAsync(long id, CancellationToken ct = default)
    {
        if (IsPilotWriteBlocked)
        {
            throw UnsupportedPilotWrite();
        }

        if (!TryEnterMutation())
        {
            return;
        }

        try
        {
            using IDisposable busy = BeginBusy();
            if (IsPilotMode && _pilotReader is not null)
            {
                AdoptPilotWriteToken();
                try
                {
                    await _pilotReader.MarkPrintedAsync(id, SchoolYear, ct).ConfigureAwait(true);
                }
                catch (BusinessRuleException ex) when (ex.Code == "OPERATION_UNCONFIRMED")
                {
                    StatusMessage = ex.Message;
                    throw;
                }
                catch (Exception ex) when (PilotIdempotentOperationRunner.IsUnresolvedOutcome(ex, ct.IsCancellationRequested))
                {
                    StatusMessage = "لم يتأكد تسجيل الطباعة. أعد المحاولة دون إرسال أمر طباعة جديد.";
                    throw;
                }

                StatusMessage = "تم تسجيل المراسلة كمطبوعة.";
                await RefreshAsync(ct).ConfigureAwait(true);
            }
            else
            {
                await _service!.MarkPrintedAsync(id, SchoolYear, ct).ConfigureAwait(true);
                StatusMessage = "تم تسجيل المراسلة كمطبوعة.";
                Letters = await _service.ListByYearAsync(SchoolYear, ct).ConfigureAwait(true);
                RebuildCandidates();
            }
        }
        finally
        {
            ExitMutation();
        }
    }

    private async Task PreviewAsync(CancellationToken ct)
    {
        if (IsPilotWriteBlocked)
        {
            return;
        }

        AbsenceCorrespondenceDocumentData? batch = CreateDocumentData();
        if (_documents is null || batch is null)
        {
            return;
        }

        using CancellationTokenSource linked =
            CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        await _documents.PreviewCorrespondenceAsync(batch, linked.Token)
            .ConfigureAwait(true);
        StatusMessage = $"تم فتح معاينة {batch.Letters.Count} مراسلة؛ لم تُحفظ بعد.";
    }

    private async Task PrintAsync(CancellationToken ct)
    {
        if (IsPilotWriteBlocked)
        {
            throw UnsupportedPilotWrite();
        }

        AbsenceCorrespondenceDocumentData? batch = CreateDocumentData();
        if (_documents is null || batch is null)
        {
            return;
        }

        if (!TryEnterMutation())
        {
            return;
        }

        try
        {
            using IDisposable busy = BeginBusy();
            using CancellationTokenSource linked =
                CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
            CancellationToken token = linked.Token;
            List<CorrespondenceLetter> drafts = batch.Letters
                .Select(letter => new CorrespondenceLetter
                {
                    StudentId = letter.StudentId,
                    StudentCode = letter.StudentCode,
                    LetterType = letter.LetterType,
                    LetterDate = letter.LetterDate,
                    TotalHours = letter.TotalHours,
                    SchoolYear = letter.SchoolYear,
                })
                .ToList();

            if (IsPilotMode && _pilotReader is not null)
            {
                await PrintPilotBatchAsync(drafts, batch, token).ConfigureAwait(true);
                return;
            }

            IReadOnlyList<long> localIds = await _service!.SaveBatchAsync(drafts, token)
                .ConfigureAwait(true);
            bool localSubmitted = await _documents
                .PrintCorrespondenceAsync(batch, token)
                .ConfigureAwait(true);
            if (localSubmitted)
            {
                await _service.MarkPrintedBatchAsync(localIds, SchoolYear, token).ConfigureAwait(true);
                StatusMessage = $"تمت طباعة وتسجيل {batch.Letters.Count} مراسلة.";
            }
            else
            {
                StatusMessage = $"حفظت {batch.Letters.Count} مراسلة كمسودة لأن الطباعة أُلغيت.";
            }

            Letters = await _service.ListByYearAsync(SchoolYear, token).ConfigureAwait(true);
            RebuildCandidates();
        }
        finally
        {
            ExitMutation();
        }
    }

    private bool TryEnterMutation() => Interlocked.CompareExchange(ref _mutationGate, 1, 0) == 0;

    private void ExitMutation() => Interlocked.Exchange(ref _mutationGate, 0);

    private async Task PrintPilotBatchAsync(
        List<CorrespondenceLetter> drafts,
        AbsenceCorrespondenceDocumentData batch,
        CancellationToken token)
    {
        AdoptPilotWriteToken();
        var client = _pilotSession?.RequireClient();
        string? sessionToken = client?.SessionToken;
        string? sessionYear = client?.SelectedSchoolYear;
        string? sessionCycle = client?.ActiveCycleCode;
        string year = SchoolYear;
        void RequirePrintScope()
        {
            var current = _pilotSession?.RequireClient();
            if (current?.SessionToken != sessionToken || current?.ActiveCycleCode != sessionCycle
                || current?.SelectedSchoolYear != sessionYear || SchoolYear != year)
            {
                StatusMessage = "تغيرت الجلسة أو السنة أو السلك. تحقق من حالة الدفعة قبل متابعة الطباعة.";
                throw new BusinessRuleException(StatusMessage, "PRINT_SCOPE_CHANGED");
            }
        }

        string fingerprint = PilotIdempotentOperationRunner.ComputeFingerprint(
            "correspondence.save-batch",
            sessionCycle ?? Cycle ?? string.Empty,
            year,
            drafts);
        if (_pilotPrintAccepted
            && _pilotPrintIds is not null
            && !string.Equals(_pilotPrintFingerprint, fingerprint, StringComparison.Ordinal))
        {
            throw new BusinessRuleException(
                "لم يتأكد تسجيل طباعة الدفعة السابقة. أعد تسجيلها قبل طباعة دفعة أخرى.",
                "OPERATION_UNCONFIRMED");
        }

        if (!string.Equals(_pilotPrintFingerprint, fingerprint, StringComparison.Ordinal))
        {
            _pilotPrintFingerprint = fingerprint;
            _pilotPrintIds = null;
            _pilotPrintAccepted = false;
            _pilotPrintUnconfirmed = false;
        }

        if (_pilotPrintUnconfirmed)
        {
            throw new BusinessRuleException(
                "لم تتأكد الطباعة ولن يُعاد إرسال أمرها تلقائيًا.",
                "PRINT_UNCONFIRMED");
        }

        if (_pilotPrintIds is null)
        {
            try
            {
                _pilotPrintIds = await _pilotReader!.SaveBatchAsync(drafts, token).ConfigureAwait(true);
            }
            catch (BusinessRuleException ex) when (ex.Code == "OPERATION_UNCONFIRMED")
            {
                StatusMessage = ex.Message;
                throw;
            }
            catch (Exception ex) when (PilotIdempotentOperationRunner.IsUnresolvedOutcome(ex, token.IsCancellationRequested))
            {
                StatusMessage = "لم يتأكد حفظ المراسلات. أعد المحاولة بنفس البيانات قبل الطباعة.";
                throw;
            }
        }

        RequirePrintScope();
        if (!_pilotPrintAccepted)
        {
            bool submitted;
            try
            {
                submitted = await _documents!.PrintCorrespondenceAsync(batch, token).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                _pilotPrintUnconfirmed = true;
                StatusMessage = "لم تتأكد الطباعة ولن يُعاد إرسال أمرها تلقائيًا.";
                throw new BusinessRuleException(StatusMessage, "PRINT_UNCONFIRMED", ex);
            }

            _pilotPrintAccepted = submitted;
            RequirePrintScope();
            if (!submitted)
            {
                StatusMessage = $"حفظت {batch.Letters.Count} مراسلة لأن الطباعة أُلغيت. لم يُسجَّل خروج ورق.";
                await RefreshAsync(token).ConfigureAwait(true);
                return;
            }
        }

        try
        {
            await _pilotReader!.MarkPrintedBatchAsync(year, _pilotPrintIds, token).ConfigureAwait(true);
        }
        catch (BusinessRuleException ex) when (ex.Code == "OPERATION_UNCONFIRMED")
        {
            StatusMessage = ex.Message;
            throw;
        }
        catch (Exception ex) when (PilotIdempotentOperationRunner.IsUnresolvedOutcome(ex, token.IsCancellationRequested))
        {
            StatusMessage = "سُلّم أمر الطباعة ولم يتأكد تسجيلها. أعد المحاولة لتسجيل الطباعة دون إعادة الإرسال.";
            throw;
        }

        _pilotPrintFingerprint = null;
        _pilotPrintIds = null;
        _pilotPrintAccepted = false;
        _pilotPrintUnconfirmed = false;
        StatusMessage = $"سُجّلت طباعة {batch.Letters.Count} مراسلة بعد تأكيد مربع الحوار. خروج الورق من الطابعة غير مؤكد هنا.";
        await RefreshAsync(token).ConfigureAwait(true);
    }

    private void AdoptPilotWriteToken()
    {
        if (_pilotSession is null)
        {
            return;
        }

        string? token = _pilotSession.RequireClient().SessionToken;
        if (string.Equals(_pilotWriteToken, token, StringComparison.Ordinal))
        {
            return;
        }

        if (_pilotWriteToken is not null)
        {
            _pilotPrintFingerprint = null;
            _pilotPrintIds = null;
            _pilotPrintAccepted = false;
            _pilotPrintUnconfirmed = false;
        }

        _pilotWriteToken = token;
    }

    private void PopulateLevels()
    {
        Levels.Clear();
        foreach (string level in AbsenceSectionOptions.Levels(_sectionCatalog))
        {
            Levels.Add(level);
        }
        if (!Levels.Contains(Level, StringComparer.Ordinal))
        {
            Level = AbsenceSectionOptions.AllLevels;
        }
    }

    private void PopulateSections()
    {
        Sections.Clear();
        Sections.Add(AbsenceSectionOptions.AllSections);
        foreach (string section in AbsenceSectionOptions.Sections(_sectionCatalog, Level))
        {
            Sections.Add(section);
        }
        if (string.IsNullOrWhiteSpace(Section) || !Sections.Contains(Section, StringComparer.Ordinal))
        {
            SetProperty(ref _section, AbsenceSectionOptions.AllSections, nameof(Section));
        }
    }

    private void RebuildCandidates()
    {
        double? minimumHours = MinimumHours;
        bool hasScopeFilter = HasActiveScopeFilter();
        HashSet<string> allowedSections = BuildAllowedSections(hasScopeFilter);
        Dictionary<string, CorrespondenceLetterDto> latestLetters =
            BuildLatestLetters();
        List<AbsenteeCandidateRow> candidates = minimumHours.HasValue
            ? _summaries
                .Select(summary => BuildCandidate(
                    summary,
                    minimumHours.Value,
                    hasScopeFilter,
                    allowedSections,
                    latestLetters))
                .OfType<AbsenteeCandidateRow>()
                .ToList()
            : [];
        candidates = candidates
            .OrderByDescending(row => row.MatchingHours)
            .ThenBy(row => row.FullName, ArabicComparer)
            .ToList();
        for (int i = 0; i < candidates.Count; i++)
        {
            candidates[i].OrderNumber = i + 1;
        }

        Candidates.Clear();
        foreach (AbsenteeCandidateRow candidate in candidates)
        {
            Candidates.Add(candidate);
        }
        _selectedCodes.IntersectWith(Candidates.Select(row => row.StudentCode));
        OnSelectionChanged();
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(AreCandidatesEmpty));
        OnPropertyChanged(nameof(HasAnyAbsenceData));
        OnPropertyChanged(nameof(ShowEmptyClearFilters));
    }

    private bool HasActiveScopeFilter() =>
        (!string.IsNullOrWhiteSpace(Section)
            && !string.Equals(Section, AbsenceSectionOptions.AllSections, StringComparison.Ordinal))
        || !string.Equals(Level, AbsenceSectionOptions.AllLevels, StringComparison.Ordinal);

    private HashSet<string> BuildAllowedSections(bool hasScopeFilter)
    {
        HashSet<string> sections = new(StringComparer.Ordinal);
        if (!hasScopeFilter)
        {
            return sections;
        }

        if (!string.IsNullOrWhiteSpace(Section)
            && !string.Equals(Section, AbsenceSectionOptions.AllSections, StringComparison.Ordinal))
        {
            sections.Add(Section!);
            return sections;
        }

        sections.UnionWith(AbsenceSectionOptions.Sections(_sectionCatalog, Level));
        return sections;
    }

    private Dictionary<string, CorrespondenceLetterDto> BuildLatestLetters() =>
        Letters
            .Where(letter => !string.IsNullOrWhiteSpace(letter.StudentCode))
            .GroupBy(letter => letter.StudentCode!, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group
                    .OrderByDescending(letter => letter.LetterDate)
                    .ThenByDescending(letter => letter.Id)
                    .First(),
                StringComparer.Ordinal);

    private AbsenteeCandidateRow? BuildCandidate(
        StudentAbsenceSummaryDto summary,
        double minimumHours,
        bool hasScopeFilter,
        HashSet<string> allowedSections,
        Dictionary<string, CorrespondenceLetterDto> latestLetters)
    {
        double matchingHours = MatchingHours(summary);
        if (matchingHours < minimumHours
            || string.IsNullOrWhiteSpace(summary.StudentCode)
            || IsOutsideSelectedSections(summary.Section, hasScopeFilter, allowedSections))
        {
            return null;
        }

        latestLetters.TryGetValue(
            summary.StudentCode!,
            out CorrespondenceLetterDto? previousLetter);
        var candidate = new AbsenteeCandidateRow(OnSelectionChanged)
        {
            StudentId = summary.StudentId,
            StudentCode = summary.StudentCode!,
            FullName = summary.FullName ?? summary.StudentCode!,
            FamilyName = summary.FamilyName,
            Section = summary.Section,
            TotalHours = summary.TotalHours,
            JustifiedHours = summary.JustifiedHours,
            UnjustifiedHours = summary.UnjustifiedHours,
            MatchingHours = matchingHours,
            LastLetterDate = previousLetter?.LetterDate,
            LastLetterType = previousLetter?.LetterType,
        };
        candidate.SetSelectedSilently(
            _selectedCodes.Contains(candidate.StudentCode));
        return candidate;
    }

    private double MatchingHours(StudentAbsenceSummaryDto summary) =>
        Metric switch
        {
            AbsenteeMetric.Unjustified => summary.UnjustifiedHours,
            AbsenteeMetric.Justified => summary.JustifiedHours,
            _ => summary.TotalHours,
        };

    private static bool IsOutsideSelectedSections(
        string? section,
        bool hasScopeFilter,
        HashSet<string> allowedSections) =>
        hasScopeFilter
        && (string.IsNullOrWhiteSpace(section) || !allowedSections.Contains(section));

    private void OnSelectionChanged()
    {
        foreach (AbsenteeCandidateRow candidate in Candidates)
        {
            if (candidate.IsSelected)
            {
                _selectedCodes.Add(candidate.StudentCode);
            }
            else
            {
                _selectedCodes.Remove(candidate.StudentCode);
            }
        }

        OnPropertyChanged(nameof(SelectedCandidateCount));
        OnPropertyChanged(nameof(HasSelectedCandidates));
        OnPropertyChanged(nameof(AllCandidatesSelected));
        OnPropertyChanged(nameof(CandidateSummary));
        RaiseCommandStates();
    }

    private AbsenceCorrespondenceDocumentData? CreateDocumentData()
    {
        if (!MinimumHours.HasValue)
        {
            return null;
        }

        var selected = Candidates
            .Where(candidate => candidate.IsSelected)
            .Select(candidate => new AbsenceCorrespondenceLetterData(
                candidate.StudentId,
                candidate.StudentCode,
                candidate.FullName,
                candidate.FamilyName,
                candidate.Section,
                candidate.TotalHours,
                candidate.JustifiedHours,
                candidate.UnjustifiedHours,
                LetterDate,
                LetterType,
                MinimumHours.Value,
                SchoolYear))
            .ToArray();
        if (selected.Length == 0)
        {
            return null;
        }

        string metricLabel = Metrics
            .First(option => option.Value == Metric)
            .Label;
        return new AbsenceCorrespondenceDocumentData(
            SchoolYear,
            AppSession.GetCycleLabel(Cycle) ?? Cycle,
            $"{metricLabel} — عتبة {MinimumHours.Value.ToString("0.##", CultureInfo.InvariantCulture)} ساعة",
            _clock.GetLocalNow(),
            selected,
            ShowSeal: ShowSeal);
    }

    private void ClearFilters()
    {
        _level = AbsenceSectionOptions.AllLevels;
        OnPropertyChanged(nameof(Level));
        PopulateSections();
        _section = AbsenceSectionOptions.AllSections;
        OnPropertyChanged(nameof(Section));
        _metric = AbsenteeMetric.Unjustified;
        OnPropertyChanged(nameof(Metric));
        _minimumHoursText = "4";
        _minimumHoursError = null;
        OnPropertyChanged(nameof(MinimumHoursText));
        OnPropertyChanged(nameof(MinimumHours));
        OnPropertyChanged(nameof(MinimumHoursError));
        RebuildCandidates();
        NotifyFilterStateChanged();
    }

    private void NotifyFilterStateChanged()
    {
        OnPropertyChanged(nameof(HasActiveFilters));
        OnPropertyChanged(nameof(ShowEmptyClearFilters));
        ClearFiltersCommand.NotifyCanExecuteChanged();
    }

    private void UpdateReadOnlyState()
    {
        if (IsPilotWriteBlocked)
        {
            IsReadOnly = true;
            ReadOnlyReason = "وضع القراءة فقط عبر الخادم المركزي؛ الحفظ والطباعة وتعليم المراسلات كمطبوعة غير متاحة.";
            StatusMessage = ReadOnlyReason;
            return;
        }

        if (_writeGuard is null || string.IsNullOrWhiteSpace(SchoolYear))
        {
            IsReadOnly = false;
            ReadOnlyReason = null;
            return;
        }

        var decision = _writeGuard.Evaluate(
            AcademicWriteIntent.ForYear(Capability.AbsenceLettersWrite, SchoolYear));
        IsReadOnly = decision.IsRefused;
        ReadOnlyReason = decision.Reason;
        if (IsReadOnly)
        {
            StatusMessage = ReadOnlyReason;
        }
    }

    private static BusinessRuleException UnsupportedPilotWrite() =>
        new(
            "هذه العملية غير متاحة في وضع القراءة فقط عبر الخادم المركزي، وتم منع الوصول إلى قاعدة البيانات المحلية.",
            "PILOT_WRITE_NOT_SUPPORTED");

    public override void Dispose()
    {
        _ownedPilotReader?.Dispose();
        base.Dispose();
    }

    private void RaiseCommandStates()
    {
        RefreshCommand.NotifyCanExecuteChanged();
        SaveCommand.NotifyCanExecuteChanged();
        MarkPrintedCommand.NotifyCanExecuteChanged();
        PreviewCommand.NotifyCanExecuteChanged();
        PrintCommand.NotifyCanExecuteChanged();
        ClearFiltersCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanOutput));
    }
}
