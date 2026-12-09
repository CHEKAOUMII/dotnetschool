using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Services;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.ImportCenter;
using Pencil2.Domain.Calendar;

namespace Pencil2.App.ImportCenter;

public sealed partial class ImportCenterViewModel
{
    private readonly SchoolCalendarService? _schoolCalendarService;
    private readonly ISchoolCalendar? _schoolCalendar;

    private string? _serverYearState;
    private DateTime? _serverReopenUntilUtc;

    public bool ShowHistoricalYearState =>
        HasImportDestination && IsHistoricalYear && (IsPilotMode || _schoolCalendar is not null);

    private bool CanManageHistoricalYear
    {
        get
        {
            if (!ShowHistoricalYearState || _messages is null)
            {
                return false;
            }

            if (IsPilotMode)
            {
                if (_pilotGateway is null)
                {
                    return false;
                }

                try
                {
                    return AccessPolicy.IsAllowed(_actorProvider.Current, Capability.YearReopen)
                        && AccessPolicy.IsAllowed(_actorProvider.Current, Capability.SchoolSettingsWrite);
                }
                catch (AuthorizationException)
                {
                    return false;
                }
            }

            if (_schoolCalendarService is null)
            {
                return false;
            }

            try
            {
                return AccessPolicy.IsAllowed(_actorProvider.Current, Capability.YearReopen);
            }
            catch (AuthorizationException)
            {
                return false;
            }
        }
    }

    private bool IsHistoricalYearReopened =>
        IsPilotMode && !string.IsNullOrWhiteSpace(_serverYearState)
            ? string.Equals(_serverYearState, "reopened", StringComparison.OrdinalIgnoreCase)
            : _schoolCalendar?.Snapshot.GetState(Context.SchoolYear) == SchoolYearState.Reopened;

    public bool CanReopenSchoolYear => CanManageHistoricalYear && !IsHistoricalYearReopened;
    public bool CanCloseSchoolYear => CanManageHistoricalYear && IsHistoricalYearReopened;
    public IAsyncRelayCommand ReopenSchoolYearCommand { get; }
    public IAsyncRelayCommand CloseSchoolYearCommand { get; }

    public string HistoricalYearStatusTitle => _localizer.GetString("Import_SchoolYear_StatusTitle");
    public string ReopenSchoolYearLabel => _localizer.GetString("Import_SchoolYear_ReopenAction");
    public string CloseSchoolYearLabel => _localizer.GetString("Import_SchoolYear_CloseAction");

    public string HistoricalYearMessage
    {
        get
        {
            if (IsHistoricalYearReopened)
            {
                DateTime? expiresUtc = IsPilotMode
                    ? (_serverReopenUntilUtc ?? _schoolCalendar?.Snapshot.FindYear(Context.SchoolYear)?.ReopenUntil)
                    : _schoolCalendar?.Snapshot.FindYear(Context.SchoolYear)?.ReopenUntil;
                if (expiresUtc is DateTime expiryValue)
                {
                    DateTime expiry = TimeZoneInfo.ConvertTimeFromUtc(
                        DateTime.SpecifyKind(expiryValue, DateTimeKind.Utc), (_clock ?? TimeProvider.System).LocalTimeZone);
                    string expiryText = expiry.ToString("yyyy/MM/dd HH:mm", CultureInfo.InvariantCulture);
                    return _localizer.GetString("Import_SchoolYear_ReopenedUntil", Context.SchoolYear, expiryText);
                }

                return $"السنة {Context.SchoolYear} مفتوحة مؤقتاً لتعديل لوائح التلاميذ والنقط واستيرادها.";
            }

            return _localizer.GetString("Import_SchoolYear_Closed", Context.SchoolYear);
        }
    }

    private void NotifyHistoricalYearState()
    {
        OnPropertyChanged(nameof(ShowHistoricalYearState));
        OnPropertyChanged(nameof(CanReopenSchoolYear));
        OnPropertyChanged(nameof(CanCloseSchoolYear));
        OnPropertyChanged(nameof(HistoricalYearMessage));
    }

    private async Task ChangeHistoricalYearStateAsync(bool reopen, CancellationToken ct)
    {
        if (!CanManageHistoricalYear || reopen == IsHistoricalYearReopened
            || (!IsPilotMode && _schoolCalendarService is null)
            || _messages is null)
        {
            NotifyHistoricalYearState();
            return;
        }

        ImportContext destination = Context;
        string action = reopen ? ReopenSchoolYearLabel : CloseSchoolYearLabel;
        string message = reopen
            ? _localizer.GetString("Import_SchoolYear_ReopenConfirm",
                destination.SchoolYear, SchoolCalendarService.DefaultReopenDays)
            : _localizer.GetString("Import_SchoolYear_CloseConfirm", destination.SchoolYear);
        var request = new ConfirmRequest(action, message, ConfirmType.Warning,
            ConfirmText: action, RequireInput: reopen,
            InputPlaceholder: reopen ? _localizer.GetString("Import_SchoolYear_ReopenReasonPlaceholder") : null);
        ConfirmResult answer = await _messages.ConfirmAsync(request, ct).ConfigureAwait(true);
        if (!answer.Confirmed || Context != destination || _actorProvider.Current.UserId != destination.ActorUserId)
        {
            return;
        }

        if (IsPilotMode)
        {
            if (_pilotGateway is null)
            {
                FailUnsupportedPilotOperation("تغيير حالة السنة الدراسية غير متاح في هذه الجلسة.");
                return;
            }

            await _pilotGateway.TransitionSchoolYearAsync(
                destination.SchoolYear,
                reopen,
                reopen ? (answer.Input ?? string.Empty) : null,
                Guid.NewGuid().ToString("N"),
                ct).ConfigureAwait(true);

            if (_schoolCalendar is Pencil2.App.Services.Pilot.PilotSchoolCalendar pilotCalendar)
            {
                await pilotCalendar.RefreshAsync(ct).ConfigureAwait(true);
            }

            if (Context == destination)
            {
                _lastServerState = null;
                InvalidatePendingPreview();
                await RefreshStateAsync(ct).ConfigureAwait(true);
                NotifyHistoricalYearState();
            }

            return;
        }

        if (reopen)
        {
            await _schoolCalendarService!.ReopenYearAsync(
                destination.SchoolYear, answer.Input ?? string.Empty, ct: ct).ConfigureAwait(true);
        }
        else
        {
            await _schoolCalendarService!.CloseYearAsync(destination.SchoolYear, ct).ConfigureAwait(true);
        }

        if (Context == destination)
        {
            InvalidatePendingPreview();
            NotifyHistoricalYearState();
        }
    }
}
