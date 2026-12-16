using Pencil2.App.Common.Errors;
using Pencil2.App.Services;
using Pencil2.Application.Staff;
using Pencil2.Contracts;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Staff;
using Pencil2.Domain.Teachers;

namespace Pencil2.App.Staff;

public sealed partial class StaffAttendanceViewModel
{
    private StaffAttendanceMonthStats? _stats;
    private string _filterTypeCode = string.Empty;
    private string _filterDate = string.Empty;
    private DateTime? _filterDateValue;
    private string _filterTeacherQuery = string.Empty;
    private string? _filterDateError;
    private bool _isSyncingFilterDate;

    private IReadOnlyList<StaffAttendanceGridRow> _rows = [];
    private StaffAttendanceGridRow? _selectedRow;
    private int _page = 1;
    private int _total;
    private int _totalPages = 1;

    // ── Stat cards (PQ-A1: month-scoped absences/lates, year-scoped total) ──

    public StaffAttendanceMonthStats? Stats
    {
        get => _stats;
        private set
        {
            if (SetProperty(ref _stats, value))
            {
                OnPropertyChanged(nameof(AbsencesThisMonth));
                OnPropertyChanged(nameof(LatesThisMonth));
                OnPropertyChanged(nameof(YearTotal));
                NotifyStatLabelsChanged();
            }
        }
    }

    public int AbsencesThisMonth => Stats?.AbsencesThisMonth ?? 0;

    public int LatesThisMonth => Stats?.LatesThisMonth ?? 0;

    public int YearTotal => Stats?.YearTotal ?? 0;

    public string CurrentMonthName => DateOnly.FromDateTime(_clock.GetLocalNow().DateTime).ToString("MMMM", ArabicCulture);

    public bool IsCurrentYearSelected
    {
        get
        {
            DateOnly today = DateOnly.FromDateTime(_clock.GetLocalNow().DateTime);
            string currentYear = SchoolYearCalendar.FromDate(today);
            return string.Equals(SchoolYear, currentYear, StringComparison.OrdinalIgnoreCase);
        }
    }

    public string AbsencesStatLabel => IsServerReadOnly
        ? "غيابات اليوم"
        : _localizer.GetString("StaffAttendance.StatAbsencesLabel", CurrentMonthName);

    public string AbsencesStatHint => IsServerReadOnly
        ? "سجلات الغياب في تاريخ الشاشة"
        : !IsCurrentYearSelected && !string.IsNullOrWhiteSpace(SchoolYear)
            ? _localizer.GetString("StaffAttendance.HistoricalMonthNotice", CurrentMonthName, SchoolYear)
            : _localizer.GetString("StaffAttendance.CurrentMonthRecords");

    public string LatesStatLabel => IsServerReadOnly
        ? "تأخرات اليوم"
        : _localizer.GetString("StaffAttendance.StatLatesLabel", CurrentMonthName);

    public string LatesStatHint => IsServerReadOnly
        ? "سجلات التأخر في تاريخ الشاشة"
        : !IsCurrentYearSelected && !string.IsNullOrWhiteSpace(SchoolYear)
            ? _localizer.GetString("StaffAttendance.HistoricalMonthNotice", CurrentMonthName, SchoolYear)
            : _localizer.GetString("StaffAttendance.CurrentMonthRecords");

    public string YearTotalStatLabel => IsServerReadOnly
        ? "أساتذة السلك"
        : _localizer.GetString("StaffAttendance.StatYearTotalLabel");

    public string YearTotalStatHint => IsServerReadOnly
        ? string.IsNullOrWhiteSpace(SchoolYear) ? string.Empty : $"الأساتذة النشطون في {SchoolYear}"
        : string.IsNullOrWhiteSpace(SchoolYear)
            ? string.Empty
            : _localizer.GetString("StaffAttendance.StatYearHint", SchoolYear);

    private void NotifyStatLabelsChanged()
    {
        OnPropertyChanged(nameof(IsCurrentYearSelected));
        OnPropertyChanged(nameof(AbsencesStatLabel));
        OnPropertyChanged(nameof(AbsencesStatHint));
        OnPropertyChanged(nameof(LatesStatLabel));
        OnPropertyChanged(nameof(LatesStatHint));
        OnPropertyChanged(nameof(YearTotalStatLabel));
        OnPropertyChanged(nameof(YearTotalStatHint));
    }

    // ── List filters ──

    public IReadOnlyList<AttendanceTypeOption> FilterTypeOptions { get; }

    public string FilterTypeCode
    {
        get => _filterTypeCode;
        set
        {
            string normalized = value ?? string.Empty;
            if (SetProperty(ref _filterTypeCode, normalized))
            {
                NotifyFilterStateChanged();
                Page = 1;
                TriggerFilterQuery();
            }
        }
    }

    /// <summary>Exact-date filter text (dd/MM/yyyy or yyyy-MM-DD; empty = all dates).</summary>
    public string FilterDate
    {
        get => _filterDate;
        set
        {
            string normalized = value ?? string.Empty;
            if (SetProperty(ref _filterDate, normalized))
            {
                if (!_isSyncingFilterDate)
                {
                    _isSyncingFilterDate = true;
                    try
                    {
                        DateTime? synced = TryParseDate(normalized, out DateOnly parsed)
                            ? parsed.ToDateTime(TimeOnly.MinValue)
                            : null;
                        SetProperty(ref _filterDateValue, synced, nameof(FilterDateValue));
                    }
                    finally
                    {
                        _isSyncingFilterDate = false;
                    }
                }

                NotifyFilterStateChanged();
                Page = 1;
                TriggerFilterQuery();
            }
        }
    }

    /// <summary>DatePicker projection synchronized with <see cref="FilterDate"/>.</summary>
    public DateTime? FilterDateValue
    {
        get => _filterDateValue;
        set
        {
            if (SetProperty(ref _filterDateValue, value))
            {
                if (!_isSyncingFilterDate)
                {
                    _isSyncingFilterDate = true;
                    try
                    {
                        string text = value is { } dt
                            ? FormatDate(DateOnly.FromDateTime(dt))
                            : string.Empty;
                        SetProperty(ref _filterDate, text, nameof(FilterDate));
                    }
                    finally
                    {
                        _isSyncingFilterDate = false;
                    }

                    NotifyFilterStateChanged();
                    Page = 1;
                    TriggerFilterQuery();
                }
            }
        }
    }

    /// <summary>Teacher name search filter for the attendance registry.</summary>
    public string FilterTeacherQuery
    {
        get => _filterTeacherQuery;
        set
        {
            if (SetProperty(ref _filterTeacherQuery, value ?? string.Empty))
            {
                NotifyFilterStateChanged();
                Page = 1;
                TriggerFilterQuery();
            }
        }
    }

    public string? FilterDateError
    {
        get => _filterDateError;
        private set
        {
            if (SetProperty(ref _filterDateError, value))
            {
                OnPropertyChanged(nameof(HasFilterDateError));
            }
        }
    }

    public bool HasFilterDateError => !string.IsNullOrEmpty(FilterDateError);

    public bool HasActiveFilters =>
        !string.IsNullOrWhiteSpace(FilterTypeCode)
        || !string.IsNullOrWhiteSpace(FilterDate)
        || !string.IsNullOrWhiteSpace(FilterTeacherQuery);

    public string EmptyTitle => HasActiveFilters
        ? _localizer.GetString("StaffAttendance.EmptyFilteredTitle")
        : _localizer.GetString("StaffAttendance.EmptyNoDataTitle");

    public string EmptyText => HasActiveFilters
        ? _localizer.GetString("StaffAttendance.EmptyFilteredText")
        : _localizer.GetString("StaffAttendance.EmptyNoDataText");

    public bool ShowEmptyClearFilters => HasActiveFilters;

    public bool ShowEmptyAddAction => !HasActiveFilters && CanWrite;

    private void NotifyFilterStateChanged()
    {
        OnPropertyChanged(nameof(HasActiveFilters));
        OnPropertyChanged(nameof(EmptyTitle));
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(ShowEmptyClearFilters));
        OnPropertyChanged(nameof(ShowEmptyAddAction));
    }

    // ── Grid & pager ──

    public IReadOnlyList<StaffAttendanceGridRow> Rows
    {
        get => _rows;
        private set => SetProperty(ref _rows, value);
    }

    public StaffAttendanceGridRow? SelectedRow
    {
        get => _selectedRow;
        set => SetProperty(ref _selectedRow, value);
    }

    public int Page
    {
        get => _page;
        private set
        {
            if (SetProperty(ref _page, value))
            {
                UpdateRangeAndCounter();
            }
        }
    }

    public int PageSize { get; } = DefaultPageSize;

    public int Total
    {
        get => _total;
        private set
        {
            if (SetProperty(ref _total, value))
            {
                UpdateRangeAndCounter();
            }
        }
    }

    public int TotalPages
    {
        get => _totalPages;
        private set => SetProperty(ref _totalPages, value);
    }

    public string RangeText
    {
        get
        {
            if (Total == 0)
            {
                return string.Empty;
            }

            int from = ((Page - 1) * PageSize) + 1;
            int to = Math.Min(Page * PageSize, Total);
            return _localizer.GetString("StaffAttendance.RangeText", from, to, Total);
        }
    }

    public string CounterText => _localizer.GetString("StaffAttendance.Counter", Total);

    private async Task LoadAsync(CancellationToken ct)
    {
        if (IsServerReadOnly)
        {
            await QueryPageAsync(ct).ConfigureAwait(true);
            return;
        }

        Stats = await _service.GetStatsAsync(ct).ConfigureAwait(true);
        await QueryPageAsync(ct).ConfigureAwait(true);
    }

    private void TriggerFilterQuery()
    {
        _queryRequestId++;
        if (!_isActivated || string.IsNullOrWhiteSpace(SchoolYear))
        {
            return;
        }

        string rawDate = FilterDate?.Trim() ?? string.Empty;
        if (!string.IsNullOrEmpty(rawDate) && !TryParseDate(rawDate, out _))
        {
            _filterDebouncer.Cancel();
            // Keep existing table rows visible while the user finishes typing; surface inline error only.
            FilterDateError = _localizer.GetString("StaffAttendance.InvalidFilterDate");
            return;
        }

        FilterDateError = null;
        ErrorMessage = null;

        _filterDebouncer.Debounce(async ct =>
        {
            using IDisposable listBusy = BeginListLoading();
            try
            {
                await QueryPageAsync(ct).ConfigureAwait(true);
                Announce(CounterText);
            }
            catch (OperationCanceledException cancellation) when (ErrorClassifier.IsCancellation(cancellation))
            {
            }
            catch (Exception ex)
            {
                SetLoadError(ex);
            }
        });
    }

    private async Task ClearFiltersAsync(CancellationToken ct)
    {
        _filterDebouncer.Cancel();
        _isSyncingFilterDate = true;
        try
        {
            _filterTypeCode = string.Empty;
            _filterDate = string.Empty;
            _filterDateValue = null;
            _filterTeacherQuery = string.Empty;
        }
        finally
        {
            _isSyncingFilterDate = false;
        }

        FilterDateError = null;
        ErrorMessage = null;
        Page = 1;
        OnPropertyChanged(nameof(FilterTypeCode));
        OnPropertyChanged(nameof(FilterDate));
        OnPropertyChanged(nameof(FilterDateValue));
        OnPropertyChanged(nameof(FilterTeacherQuery));
        NotifyFilterStateChanged();

        if (_isActivated && !string.IsNullOrWhiteSpace(SchoolYear))
        {
            using IDisposable listBusy = BeginListLoading();
            try
            {
                await QueryPageAsync(ct).ConfigureAwait(true);
                Announce(CounterText);
            }
            catch (OperationCanceledException cancellation) when (ErrorClassifier.IsCancellation(cancellation))
            {
            }
            catch (Exception ex)
            {
                SetLoadError(ex);
            }
        }
    }

    private async Task GoToPageAsync(int targetPage, CancellationToken ct)
    {
        if (targetPage < 1 || targetPage > TotalPages || targetPage == Page)
        {
            return;
        }

        Page = targetPage;
        using IDisposable listBusy = BeginListLoading();
        try
        {
            await QueryPageAsync(ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException cancellation) when (ErrorClassifier.IsCancellation(cancellation))
        {
        }
        catch (Exception ex)
        {
            SetLoadError(ex);
        }
    }

    private async Task ReloadAsync(CancellationToken ct)
    {
        ErrorMessage = null;
        using IDisposable listBusy = BeginListLoading();
        try
        {
            if (!IsServerReadOnly)
            {
                Stats = await _service.GetStatsAsync(ct).ConfigureAwait(true);
            }

            await QueryPageAsync(ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException cancellation) when (ErrorClassifier.IsCancellation(cancellation))
        {
        }
        catch (Exception ex)
        {
            SetLoadError(ex);
        }
    }

    private async Task DeleteRowAsync(StaffAttendanceGridRow? row, CancellationToken ct)
    {
        if (row is null || !CanWrite)
        {
            return;
        }

        string title = _localizer.GetString("StaffAttendance.DeleteTitle");
        string message = _localizer.GetString(
            "StaffAttendance.DeleteMessage", row.TeacherName, row.DateText);
        string confirmLabel = _localizer.GetString("StaffAttendance.DeleteConfirmButton");

        bool confirmed = _messages is not null
            ? (await _messages.ConfirmAsync(
                new ConfirmRequest(title, message, ConfirmType.Danger, ConfirmText: confirmLabel), ct)
                .ConfigureAwait(true)).Confirmed
            : await _prompts.ConfirmAsync(title, message, ct).ConfigureAwait(true);
        if (!confirmed)
        {
            return;
        }

        try
        {
            await _service.DeleteAsync(row.Record.Id, ct).ConfigureAwait(true);
            string deletedMessage = _localizer.GetString("StaffAttendance.Deleted");
            _prompts.Toast(deletedMessage);
            Announce(deletedMessage);
            if (EditingId == row.Record.Id)
            {
                ResetForm();
            }

            await ReloadAsync(ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException cancellation) when (ErrorClassifier.IsCancellation(cancellation))
        {
        }
        catch (Exception ex)
        {
            ReportError(ex);
        }
    }

    private void SetLoadError(Exception ex)
    {
        UserError error = DescribeError(ex);
        if (error.Kind == ErrorKind.Cancelled)
        {
            return;
        }

        ErrorMessage = error.Kind is ErrorKind.Expected or ErrorKind.Known
            ? error.Message
            : _localizer.GetString("StaffAttendance.LoadError") + error.ReferenceSuffix;
    }

    private async Task QueryPageAsync(CancellationToken ct)
    {
        if (IsServerReadOnly)
        {
            await QueryServerScreenAsync(ct).ConfigureAwait(true);
            return;
        }

        int queryRequestId = ++_queryRequestId;
        AttendanceType? typeFilter = FilterTypeCode switch
        {
            AttendanceTypeCodes.Absence => AttendanceType.Absence,
            AttendanceTypeCodes.Late => AttendanceType.Late,
            _ => null,
        };

        DateOnly? dateFilter = null;
        string rawFilterDate = FilterDate?.Trim() ?? string.Empty;
        if (!string.IsNullOrEmpty(rawFilterDate))
        {
            if (!TryParseDate(rawFilterDate, out DateOnly parsedFilterDate))
            {
                FilterDateError = _localizer.GetString("StaffAttendance.InvalidFilterDate");
                return;
            }

            dateFilter = parsedFilterDate;
        }

        FilterDateError = null;
        ErrorMessage = null;

        var filter = new StaffAttendanceEntryFilter(
            SchoolYear: SchoolYear,
            From: dateFilter,
            To: dateFilter,
            Type: typeFilter,
            Page: Page,
            PageSize: PageSize,
            TeacherQuery: NullIfBlank(FilterTeacherQuery));

        StaffAttendancePage result = await _service.QueryAsync(filter, ct).ConfigureAwait(true);
        if (queryRequestId != _queryRequestId || ct.IsCancellationRequested)
        {
            return;
        }

        // Clamp page BEFORE computing row offset so deleting the last item on page N
        // numbers the returned page N-1 rows accurately.
        int newTotal = result.Total;
        int newTotalPages = Math.Max(1, (int)Math.Ceiling((double)newTotal / PageSize));
        int effectivePage = Math.Clamp(Page, 1, newTotalPages);
        if (effectivePage != _page)
        {
            _page = effectivePage;
            OnPropertyChanged(nameof(Page));
        }

        int offset = (effectivePage - 1) * PageSize;
        List<StaffAttendanceGridRow> rows = new(result.Rows.Count);
        for (int i = 0; i < result.Rows.Count; i++)
        {
            rows.Add(ToGridRow(offset + i + 1, result.Rows[i]));
        }

        Rows = rows;
        Total = newTotal;
        TotalPages = newTotalPages;

        if (SelectedRow is not null && !Rows.Any(r => r.Record.Id == SelectedRow.Record.Id))
        {
            SelectedRow = null;
        }

        UpdateRangeAndCounter();
    }

    private StaffAttendanceGridRow ToGridRow(int index, StaffAttendanceRow row)
    {
        StaffAttendanceRecord record = row.Record;
        string typeLabel = record.Type == AttendanceType.Late
            ? _localizer.GetString("StaffAttendance.TypeLate")
            : _localizer.GetString("StaffAttendance.TypeAbsence");
        string periodLabel = record.Type == AttendanceType.Late
            ? "—"
            : record.AbsencePeriod switch
            {
                AbsencePeriod.Morning => _localizer.GetString("StaffAttendance.PeriodMorning"),
                AbsencePeriod.Afternoon => _localizer.GetString("StaffAttendance.PeriodAfternoon"),
                _ => _localizer.GetString("StaffAttendance.PeriodFullDay"),
            };
        string timeText = record.Type == AttendanceType.Late
            ? _localizer.GetString(
                "StaffAttendance.LateSummary", record.ArrivalTime ?? "—", record.LateDuration ?? 0)
            : row.ScheduleBlocks is { Count: > 0 } blocks
                ? string.Join(", ", blocks)
                : "—";
        // Sections column applies to absences only (late rows show '—').
        string sections = record.Type == AttendanceType.Late || row.AffectedSections.Count == 0
            ? "—"
            : string.Join(", ", row.AffectedSections);

        return new StaffAttendanceGridRow(
            index,
            row,
            FormatDate(record.AttendanceDate),
            typeLabel,
            periodLabel,
            timeText,
            record.Reason ?? "—",
            sections,
            IsBeingEdited: EditingId == record.Id);
    }

    private void UpdateEditingRowMarkers()
    {
        if (Rows.Count == 0)
        {
            return;
        }

        bool changed = false;
        List<StaffAttendanceGridRow> updated = new(Rows.Count);
        foreach (StaffAttendanceGridRow row in Rows)
        {
            bool isEditingRow = EditingId == row.Record.Id;
            if (row.IsBeingEdited != isEditingRow)
            {
                changed = true;
                updated.Add(row with { IsBeingEdited = isEditingRow });
            }
            else
            {
                updated.Add(row);
            }
        }

        if (changed)
        {
            Rows = updated;
        }
    }

    private void UpdateRangeAndCounter()
    {
        OnPropertyChanged(nameof(RangeText));
        OnPropertyChanged(nameof(CounterText));
    }

    private async Task QueryServerScreenAsync(CancellationToken ct)
    {
        int queryRequestId = ++_queryRequestId;
        if (!string.IsNullOrWhiteSpace(FilterDate) && !TryParseDate(FilterDate, out _))
        {
            FilterDateError = _localizer.GetString("StaffAttendance.InvalidFilterDate");
            return;
        }

        DateOnly attendanceDate = ResolveServerAttendanceDate();
        FilterDateError = null;
        ErrorMessage = null;

        if (_teachersStaffScreen is null)
        {
            throw new BusinessRuleException(
                "عميل شاشة الحضور غير مسجّل في وضع الخادم.",
                "PILOT_SCREEN_NOT_REGISTERED");
        }

        bool cacheMatches = _cachedServerAttendance is not null
            && string.Equals(_cachedServerAttendance.SchoolYear, SchoolYear, StringComparison.Ordinal)
            && _cachedServerAttendance.Date == attendanceDate;
        if (!cacheMatches)
        {
            _pilotSession?.SyncDestination(_actor.Current.CycleCode, SchoolYear);
            StaffAttendanceScreenResponse screen = await _teachersStaffScreen
                .LoadStaffAttendanceAsync(SchoolYear, attendanceDate, ct)
                .ConfigureAwait(true);
            if (queryRequestId != _queryRequestId || ct.IsCancellationRequested)
            {
                return;
            }

            _cachedServerAttendance = screen;
        }

        StaffAttendanceScreenResponse loaded = _cachedServerAttendance
            ?? throw new BusinessRuleException("تعذر تحميل شاشة الحضور من الخادم.", "PILOT_SCREEN_EMPTY");
        if (queryRequestId != _queryRequestId || ct.IsCancellationRequested)
        {
            return;
        }

        List<StaffAttendanceEntryDto> matched = loaded.Entries
            .Where(MatchesServerAttendanceFilter)
            .ToList();
        int newTotal = matched.Count;
        int newTotalPages = Math.Max(1, (int)Math.Ceiling((double)newTotal / PageSize));
        int effectivePage = Math.Clamp(Page, 1, newTotalPages);
        if (effectivePage != _page)
        {
            _page = effectivePage;
            OnPropertyChanged(nameof(Page));
        }

        int offset = (effectivePage - 1) * PageSize;
        List<StaffAttendanceGridRow> rows = new(Math.Min(PageSize, Math.Max(0, matched.Count - offset)));
        for (int i = offset; i < matched.Count && i < offset + PageSize; i++)
        {
            rows.Add(ToGridRow(i + 1, MapServerAttendanceRow(loaded, matched[i])));
        }

        Rows = rows;
        Total = newTotal;
        TotalPages = newTotalPages;
        Stats = new StaffAttendanceMonthStats(
            loaded.Entries.Count(static entry => AttendanceTypeCodes.Parse(entry.Status) == AttendanceType.Absence),
            loaded.Entries.Count(static entry => AttendanceTypeCodes.Parse(entry.Status) == AttendanceType.Late),
            loaded.TotalTeachers);
        if (SelectedRow is not null && !Rows.Any(row => row.Record.Id == SelectedRow.Record.Id))
        {
            SelectedRow = null;
        }

        UpdateRangeAndCounter();
        NotifyStatLabelsChanged();
    }

    private DateOnly ResolveServerAttendanceDate()
    {
        if (TryParseDate(FilterDate, out DateOnly parsed))
        {
            return parsed;
        }

        DateOnly today = DateOnly.FromDateTime(_clock.GetLocalNow().DateTime);
        _isSyncingFilterDate = true;
        try
        {
            _filterDate = today.ToString(DisplayDateFormat, Invariant);
            _filterDateValue = today.ToDateTime(TimeOnly.MinValue);
        }
        finally
        {
            _isSyncingFilterDate = false;
        }

        OnPropertyChanged(nameof(FilterDate));
        OnPropertyChanged(nameof(FilterDateValue));
        NotifyFilterStateChanged();
        return today;
    }

    private bool MatchesServerAttendanceFilter(StaffAttendanceEntryDto entry)
    {
        if (!string.IsNullOrWhiteSpace(FilterTypeCode))
        {
            string? expected = FilterTypeCode.Trim();
            if (!string.Equals(entry.Status?.Trim(), expected, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        if (!string.IsNullOrWhiteSpace(FilterTeacherQuery)
            && (entry.TeacherName ?? string.Empty).Contains(FilterTeacherQuery.Trim(), StringComparison.OrdinalIgnoreCase) == false)
        {
            return false;
        }

        return true;
    }

    private static StaffAttendanceRow MapServerAttendanceRow(
        StaffAttendanceScreenResponse screen,
        StaffAttendanceEntryDto entry)
    {
        AttendanceType type = AttendanceTypeCodes.Parse(entry.Status) ?? AttendanceType.Absence;
        int? lateMinutes = null;
        if (type == AttendanceType.Late && entry.Hours is double hours && hours > 0)
        {
            int minutes = (int)Math.Round(hours * 60d, MidpointRounding.AwayFromZero);
            if (minutes > 0)
            {
                lateMinutes = minutes;
            }
        }

        int id = entry.Id is > 0 and <= int.MaxValue ? (int)entry.Id : 0;
        int? teacherId = entry.TeacherId is long rawTeacherId && rawTeacherId is > 0 and <= int.MaxValue
            ? (int)rawTeacherId
            : null;
        StaffAttendanceRecord record = new()
        {
            Id = id,
            TeacherId = teacherId,
            TeacherName = entry.TeacherName,
            AttendanceDate = screen.Date,
            Type = type,
            AbsencePeriod = AbsencePeriod.FullDay,
            Reason = entry.Reason,
            Notes = entry.Notes,
            LateDuration = lateMinutes,
            SchoolYear = screen.SchoolYear,
        };
        return new StaffAttendanceRow(record, []);
    }
}
