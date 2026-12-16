// Director-only office directory (settings-offices). The one-time enrollment
// token is kept only in this view-model until the page closes or the pilot
// session stamp changes. Directory rows never carry it, and a response that
// arrives after a session switch is dropped.
using System.Net;
using System.Net.Http;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.Application.Auth;
using Pencil2.Contracts.Client;
using Pencil2.Contracts.Tenancy;
using Pencil2.Domain.Common;

namespace Pencil2.App.Settings;

/// <summary>Secret-free row for a bound office workstation.</summary>
public sealed class OfficeBindingRow
{
    public OfficeBindingRow(
        Guid bindingId,
        string officeLabel,
        string status,
        string detail,
        bool canRevoke)
    {
        BindingId = bindingId;
        OfficeLabel = officeLabel;
        Status = status;
        Detail = detail;
        CanRevoke = canRevoke;
    }

    public Guid BindingId { get; }
    public string OfficeLabel { get; }
    public string Status { get; }
    public string Detail { get; }
    public bool CanRevoke { get; }
}

/// <summary>Secret-free row for an issued office enrollment.</summary>
public sealed class OfficeEnrollmentRow
{
    public OfficeEnrollmentRow(Guid enrollmentId, string officeLabel, string detail)
    {
        EnrollmentId = enrollmentId;
        OfficeLabel = officeLabel;
        Detail = detail;
    }

    public Guid EnrollmentId { get; }
    public string OfficeLabel { get; }
    public string Detail { get; }
}

/// <summary>
/// Settings page where a <c>directeur</c> lists office bindings, issues one
/// enrollment token, and revokes a binding after confirmation.
/// </summary>
public sealed class OfficeDirectoryViewModel : PageViewModel, IPageActivation
{
    public const string PageId = "settings-offices";
    private const int MaxOfficeLabelLength = 120;

    private readonly PilotSessionState _session;
    private readonly ILocalizer _localizer;
    private readonly PilotIdempotentOperationRunner _operations;
    private readonly IMessageService? _messages;
    private readonly IUserPrompts? _prompts;
    private readonly IActorProvider? _actor;
    private readonly object _gate = new();
    private readonly IAsyncRelayCommand _loadCommand;
    private readonly IAsyncRelayCommand _issueCommand;
    private readonly IAsyncRelayCommand<OfficeBindingRow> _revokeCommand;

    private SessionStamp? _observedStamp;
    private int _applyGeneration;
    private int _appliedGeneration = -1;
    private bool _closed;
    private string? _issuedToken;
    private string _issuedOffice = string.Empty;
    private string _issuedExpires = string.Empty;
    private string _enrollmentLabel = string.Empty;
    private string _statusMessage = string.Empty;
    private OfficeBindingRow[] _bindings = [];
    private OfficeEnrollmentRow[] _enrollments = [];
    private SuspendedOfficeBindingDto[] _suspended = [];

    public OfficeDirectoryViewModel(
        PilotSessionState session,
        ILocalizer localizer,
        ICommandErrorSink errors,
        PilotIdempotentOperationRunner operations,
        IMessageService? messages = null,
        IUserPrompts? prompts = null,
        IActorProvider? actor = null)
        : base(errors)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _localizer = localizer ?? throw new ArgumentNullException(nameof(localizer));
        _operations = operations ?? throw new ArgumentNullException(nameof(operations));
        _messages = messages;
        _prompts = prompts;
        _actor = actor;
        _observedStamp = ReadStamp();
        _session.StateChanged += OnSessionChanged;

        _loadCommand = GuardedCommand(LoadAsync, () => IsDirector && !IsBusy);
        _issueCommand = GuardedCommand(
            IssueAsync,
            () => IsDirector && !IsBusy && !string.IsNullOrWhiteSpace(EnrollmentLabel));
        _revokeCommand = GuardedCommand<OfficeBindingRow>(RevokeAsync, CanStartRevoke);
        LoadSuspensionsCommand = GuardedCommand(LoadSuspensionsAsync, () => IsDirector && !IsBusy);
        ReapproveCommand = GuardedCommand<SuspendedOfficeBindingDto>(ReapproveAsync,
            row => IsDirector && !IsBusy && row is { CanReapprove: true } && _suspended.Contains(row));
        DismissIssuedCommand = GuardedSyncCommand(DismissIssued);
        CopyIssuedCommand = GuardedSyncCommand(CopyIssued, () => HasIssuedEnrollment);
    }

    public IAsyncRelayCommand LoadCommand => _loadCommand;
    public IAsyncRelayCommand IssueCommand => _issueCommand;
    public IAsyncRelayCommand<OfficeBindingRow> RevokeCommand => _revokeCommand;
    public IAsyncRelayCommand LoadSuspensionsCommand { get; }
    public IAsyncRelayCommand<SuspendedOfficeBindingDto> ReapproveCommand { get; }
    public IReadOnlyList<SuspendedOfficeBindingDto> Suspended => _suspended;
    public string SuspendedLabel => Text("Offices.Suspended");
    public string ReapproveLabel => Text("Offices.Reapprove");
    public bool ShowSuspensions => IsDirector && DirectorLicensing.DirectorLicensingOptions.FromEnvironment().Enabled;
    public IRelayCommand DismissIssuedCommand { get; }
    public IRelayCommand CopyIssuedCommand { get; }

    public bool IsIdle => !IsBusy;
    public bool IsDirector => ResolveDirector();

    public string PageTitle => Text("Offices.Title");
    public string PageSubtitle => Text("Offices.Subtitle");
    public string RefreshLabel => Text("Offices.Refresh");
    public string BusyText => Text("Offices.Busy");
    public string IssueHeading => Text("Offices.IssueHeading");
    public string IssueHint => Text("Offices.IssueHint");
    public string LabelCaption => Text("Offices.Label");
    public string LabelWatermark => Text("Offices.LabelWatermark");
    public string IssueButtonLabel => Text("Offices.IssueButton");
    public string IssuedHeading => Text("Offices.IssuedHeading");
    public string IssuedOnce => Text("Offices.IssuedOnce");
    public string IssuedTokenCaption => Text("Offices.IssuedTokenCaption");
    public string DismissLabel => Text("Offices.Dismiss");
    public string CopyLabel => Text("Offices.Copy");
    public string BindingsHeading => Text("Offices.BindingsHeading");
    public string EnrollmentsHeading => Text("Offices.EnrollmentsHeading");
    public string EmptyBindingsText => Text("Offices.EmptyBindings");
    public string EmptyEnrollmentsText => Text("Offices.EmptyEnrollments");
    public string RevokeLabel => Text("Offices.Revoke");
    public string DirecteurOnlyText => Text("Offices.DirecteurOnly");

    public string EnrollmentLabel
    {
        get => _enrollmentLabel;
        set
        {
            if (SetProperty(ref _enrollmentLabel, value))
            {
                _issueCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public IReadOnlyList<OfficeBindingRow> Bindings => _bindings;
    public IReadOnlyList<OfficeEnrollmentRow> Enrollments => _enrollments;
    public bool HasBindings => _bindings.Length > 0;
    public bool HasEnrollments => _enrollments.Length > 0;
    public bool HasIssuedEnrollment => IssuedEnrollmentToken.Length > 0;
    public string IssuedOfficeText => HasIssuedEnrollment ? Text("Offices.IssuedOffice", _issuedOffice) : string.Empty;
    public string IssuedExpiresText => HasIssuedEnrollment ? _issuedExpires : string.Empty;

    public string IssuedEnrollmentToken
    {
        get
        {
            lock (_gate)
            {
                return _issuedToken ?? string.Empty;
            }
        }
    }

    public Task ActivateAsync(CancellationToken ct = default)
    {
        if (IsBusy)
        {
            return Task.CompletedTask;
        }

        return LoadWithBusyAsync(ct);
    }

    public override void Dispose()
    {
        lock (_gate)
        {
            if (_closed)
            {
                base.Dispose();
                return;
            }

            _closed = true;
            _issuedToken = null;
            Interlocked.Increment(ref _applyGeneration);
        }

        _session.StateChanged -= OnSessionChanged;
        base.Dispose();
    }

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(IsBusy))
        {
            base.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(IsIdle)));
            RefreshCommands();
        }
    }

    private async Task LoadWithBusyAsync(CancellationToken ct)
    {
        using IDisposable busy = BeginBusy();
        await LoadAsync(ct).ConfigureAwait(true);
    }

    private Task LoadAsync(CancellationToken ct) => LoadDirectoryAsync(rememberFailure: true, ct);

    private async Task IssueAsync(CancellationToken ct)
    {
        if (!ResolveDirector())
        {
            StatusMessage = Text("Offices.DirecteurOnly");
            return;
        }

        string label = EnrollmentLabel.Trim();
        if (!IsAcceptableLabel(label))
        {
            StatusMessage = LabelProblem(label);
            return;
        }

        int generation = CurrentGeneration;
        DropIssuedSecret();
        NotifyIssued();
        try
        {
            PilotSessionState.RequestScope scope = _session.CaptureScope();
            CreateOfficeEnrollmentResponse created = await _session.ExecuteAsync(
                scope,
                (client, token) => client.CreateOfficeEnrollmentAsync(new CreateOfficeEnrollmentRequest(label), token),
                ct).ConfigureAwait(true);
            if (string.IsNullOrEmpty(created.EnrollmentToken))
            {
                StatusMessage = Text("Offices.RequestFailed");
                return;
            }

            if (!TryStoreIssued(generation, scope, created))
            {
                StatusMessage = Text("Offices.SessionChanged");
                return;
            }

            NotifyIssued();
            await LoadDirectoryAsync(rememberFailure: true, ct).ConfigureAwait(true);
            if (generation == CurrentGeneration && HasIssuedEnrollment)
            {
                StatusMessage = Text("Offices.IssuedOnce");
            }
        }
        catch (Exception ex) when (HandleExpected(ex))
        {
        }
    }

    private async Task LoadSuspensionsAsync(CancellationToken ct)
    {
        _suspended = [];
        OnPropertyChanged(nameof(Suspended));
        if (!IsDirector)
        {
            return;
        }
        int generation = CurrentGeneration;
        try
        {
            var scope = _session.CaptureScope();
            SuspendedOfficesResponse result = await _session.ExecuteAsync(scope,
                static (client, token) => client.GetSuspendedOfficesAsync(token), ct).ConfigureAwait(true);
            if (ScopeStillCurrent(generation, scope))
            {
                _suspended = result.Offices.Where(o => o.BindingId != Guid.Empty && o.CanReapprove
                    && o.PreviousStatus == OfficeBindingStatuses.Active).ToArray();
                OnPropertyChanged(nameof(Suspended));
                StatusMessage = _suspended.Length == 0 ? Text("Offices.NoneSuspended") : string.Empty;
            }
        }
        catch (Exception ex) when (HandleExpected(ex)) { }
    }

    private async Task ReapproveAsync(SuspendedOfficeBindingDto row, CancellationToken ct)
    {
        if (!IsDirector || !row.CanReapprove || !_suspended.Contains(row))
        {
            return;
        }
        int generation = CurrentGeneration;
        try
        {
            var scope = _session.CaptureScope();
            string message = Text("Offices.ConfirmReapprove", row.OfficeLabel);
            bool confirmed = _messages is not null
                ? (await _messages.ConfirmAsync(new ConfirmRequest(ReapproveLabel, message, ConfirmType.Danger,
                    ConfirmText: ReapproveLabel, CancelText: Text("Offices.Cancel")), ct).ConfigureAwait(true)).Confirmed
                : _prompts is not null && await _prompts.ConfirmAsync(ReapproveLabel, message, ct).ConfigureAwait(true);
            if (!confirmed || !ScopeStillCurrent(generation, scope) || !_suspended.Contains(row))
            {
                return;
            }
            DropIssuedSecret();
            NotifyIssued();
            CreateOfficeEnrollmentResponse created = await _session.ExecuteAsync(scope,
                (client, token) => client.ReapproveOfficeAsync(row.BindingId, token), ct).ConfigureAwait(true);
            if (string.IsNullOrWhiteSpace(created.EnrollmentToken) || !TryStoreIssued(generation, scope, created))
            {
                StatusMessage = Text("Offices.RequestFailed");
                return;
            }
            _suspended = _suspended.Where(o => o.BindingId != row.BindingId).ToArray();
            OnPropertyChanged(nameof(Suspended));
            NotifyIssued();
            await LoadDirectoryAsync(rememberFailure: true, ct).ConfigureAwait(true);
            if (generation == CurrentGeneration && HasIssuedEnrollment)
            {
                StatusMessage = Text("Offices.IssuedOnce");
            }
        }
        catch (Exception ex) when (HandleExpected(ex)) { }
    }

    private async Task RevokeAsync(OfficeBindingRow row, CancellationToken ct)
    {
        if (!CanRevokeRow(row))
        {
            return;
        }

        if (!await ConfirmRevokeAsync(row.OfficeLabel, ct).ConfigureAwait(true))
        {
            return;
        }

        int generation = CurrentGeneration;
        try
        {
            PilotSessionState.RequestScope scope = _session.CaptureScope();
            if (!ScopeStillCurrent(generation, scope))
            {
                StatusMessage = Text("Offices.SessionChanged");
                return;
            }

            RevokeOfficeBindingResponse revoked = await _operations.ExecuteAsync(
                "office-bindings.revoke",
                scope.CycleCode ?? string.Empty,
                scope.SchoolYear ?? string.Empty,
                row.BindingId,
                (operationId, token) => _session.ExecuteAsync(
                    scope,
                    (client, innerCt) => client.RevokeOfficeBindingAsync(row.BindingId, operationId, innerCt),
                    token),
                ct).ConfigureAwait(true);
            if (!ScopeStillCurrent(generation, scope))
            {
                StatusMessage = Text("Offices.SessionChanged");
                return;
            }

            MarkRevoked(row.BindingId);
            await LoadDirectoryAsync(rememberFailure: false, ct).ConfigureAwait(true);
            if (generation == CurrentGeneration)
            {
                StatusMessage = Text("Offices.Revoked", row.OfficeLabel, revoked.RevokedSessionCount);
            }
        }
        catch (Exception ex) when (HandleExpected(ex))
        {
        }
    }

    private async Task LoadDirectoryAsync(bool rememberFailure, CancellationToken ct)
    {
        if (!ResolveDirector())
        {
            StatusMessage = Text("Offices.DirecteurOnly");
            return;
        }

        int generation = CurrentGeneration;
        try
        {
            PilotSessionState.RequestScope scope = _session.CaptureScope();
            OfficeBindingDirectoryResponse directory = await _session.ExecuteAsync(
                scope,
                static (client, token) => client.GetOfficeBindingsAsync(token),
                ct).ConfigureAwait(true);
            if (!ScopeStillCurrent(generation, scope))
            {
                return;
            }

            ApplyDirectory(directory, generation);
        }
        catch (Exception ex) when (HandleExpected(ex, rememberFailure))
        {
        }
    }

    private void ApplyDirectory(OfficeBindingDirectoryResponse directory, int generation)
    {
        OfficeBindingRow[] bindings = directory.Bindings.Select(MapBinding).ToArray();
        OfficeEnrollmentRow[] enrollments = directory.Enrollments.Select(MapEnrollment).ToArray();
        lock (_gate)
        {
            if (_closed || generation != Volatile.Read(ref _applyGeneration))
            {
                return;
            }

            _bindings = bindings;
            _enrollments = enrollments;
            _appliedGeneration = generation;
        }

        NotifyDirectory();
        if (generation == CurrentGeneration)
        {
            StatusMessage = string.Empty;
        }
    }

    private OfficeBindingRow MapBinding(OfficeBindingSummaryDto dto)
    {
        string created = FormatTimestamp(dto.CreatedAtUtc);
        string lastUsed = dto.LastUsedAtUtc is { } used ? FormatTimestamp(used) : "—";
        string createdBy = string.IsNullOrWhiteSpace(dto.CreatedByUserName) ? "—" : dto.CreatedByUserName.Trim();
        string detail = string.Join(" · ",
            Text("Offices.Column.Status") + ": " + StatusLabel(dto.Status),
            Text("Offices.Column.Created") + ": " + created,
            Text("Offices.Column.LastUsed") + ": " + lastUsed,
            Text("Offices.Column.CreatedBy") + ": " + createdBy);
        bool canRevoke = string.Equals(dto.Status, OfficeBindingStatuses.Active, StringComparison.Ordinal);
        return new OfficeBindingRow(dto.BindingId, dto.OfficeLabel ?? string.Empty, dto.Status, detail, canRevoke);
    }

    private OfficeEnrollmentRow MapEnrollment(OfficeEnrollmentSummaryDto dto)
    {
        string detail = string.Join(" · ",
            Text("Offices.Column.Status") + ": " + StatusLabel(dto.Status),
            Text("Offices.Column.Expires") + ": " + FormatTimestamp(dto.ExpiresAtUtc));
        return new OfficeEnrollmentRow(dto.EnrollmentId, dto.OfficeLabel ?? string.Empty, detail);
    }

    private void MarkRevoked(Guid bindingId)
    {
        lock (_gate)
        {
            _bindings = _bindings.Select(row => row.BindingId == bindingId
                ? new OfficeBindingRow(row.BindingId, row.OfficeLabel, OfficeBindingStatuses.Revoked, row.Detail, canRevoke: false)
                : row).ToArray();
        }

        NotifyDirectory();
    }

    private bool TryStoreIssued(int generation, PilotSessionState.RequestScope scope, CreateOfficeEnrollmentResponse created)
    {
        if (!ScopeStillCurrent(generation, scope))
        {
            return false;
        }

        string expires = Text("Offices.IssuedExpires", FormatTimestamp(created.ExpiresAtUtc));
        lock (_gate)
        {
            if (_closed || generation != Volatile.Read(ref _applyGeneration))
            {
                return false;
            }

            _issuedToken = created.EnrollmentToken;
            _issuedOffice = created.OfficeLabel ?? string.Empty;
            _issuedExpires = expires;
            if (generation != Volatile.Read(ref _applyGeneration))
            {
                _issuedToken = null;
                _issuedOffice = string.Empty;
                _issuedExpires = string.Empty;
                return false;
            }

            return true;
        }
    }

    private void DismissIssued()
    {
        DropIssuedSecret();
        NotifyIssued();
    }

    private void CopyIssued()
    {
        string token = IssuedEnrollmentToken;
        if (token.Length == 0)
        {
            return;
        }

        try
        {
            System.Windows.Clipboard.SetDataObject(token);
            StatusMessage = Text("Offices.Copied");
        }
        catch (Exception)
        {
            StatusMessage = Text("Offices.CopyFailed");
        }
    }

    private void DropIssuedSecret()
    {
        lock (_gate)
        {
            _issuedToken = null;
            _issuedOffice = string.Empty;
            _issuedExpires = string.Empty;
        }
    }

    private async Task<bool> ConfirmRevokeAsync(string officeLabel, CancellationToken ct)
    {
        string title = Text("Offices.RevokeConfirmTitle");
        string message = Text("Offices.RevokeConfirmMessage", officeLabel);
        if (_messages is not null)
        {
            ConfirmResult result = await _messages.ConfirmAsync(new ConfirmRequest(
                title,
                message,
                ConfirmType.Danger,
                ConfirmText: Text("Offices.RevokeConfirmAction"),
                CancelText: Text("Offices.Cancel")), ct).ConfigureAwait(true);
            return result.Confirmed;
        }

        return _prompts is not null && await _prompts.ConfirmAsync(title, message, ct).ConfigureAwait(true);
    }

    private bool HandleExpected(Exception exception, bool rememberFailure = true)
    {
        if (exception is OperationCanceledException)
        {
            return true;
        }

        if (exception is BusinessRuleException business && IsStale(business))
        {
            StatusMessage = Text("Offices.SessionChanged");
            return true;
        }

        if (exception is AuthorizationException)
        {
            DropIssuedSecret();
            NotifyIssued();
            StatusMessage = Text("Offices.AuthRequired");
            return true;
        }

        if (exception is Pencil2ApiException api)
        {
            if (rememberFailure)
            {
                StatusMessage = MapApi(api);
            }

            return true;
        }

        if (exception is HttpRequestException)
        {
            if (rememberFailure)
            {
                StatusMessage = Text("Offices.Unavailable");
            }

            return true;
        }

        return false;
    }

    private string MapApi(Pencil2ApiException exception)
    {
        if (string.Equals(exception.ErrorCode, OfficeBindingErrorCodes.DirecteurOnly, StringComparison.OrdinalIgnoreCase))
        {
            return Text("Offices.DirecteurOnly");
        }

        if (string.Equals(exception.ErrorCode, OfficeBindingErrorCodes.BindingNotFound, StringComparison.OrdinalIgnoreCase))
        {
            return Text("Offices.BindingNotFound");
        }

        if (string.Equals(exception.ErrorCode, OfficeBindingErrorCodes.InvalidInput, StringComparison.OrdinalIgnoreCase))
        {
            return Text("Offices.InvalidInput");
        }

        if (exception.StatusCode == HttpStatusCode.Unauthorized)
        {
            return Text("Offices.AuthRequired");
        }

        return Text("Offices.RequestFailed");
    }

    private static bool IsStale(BusinessRuleException exception) =>
        string.Equals(exception.Code, AcademicWriteGuardErrorCodes.NonCurrentYear, StringComparison.Ordinal)
        || string.Equals(exception.Code, "STALE_LOGIN", StringComparison.Ordinal);

    private bool ScopeStillCurrent(int generation, PilotSessionState.RequestScope scope)
    {
        if (_closed || generation != CurrentGeneration)
        {
            return false;
        }

        SessionStamp? now = ReadStamp();
        return now is { } stamp
            && stamp.Epoch == scope.Epoch
            && string.Equals(stamp.Token, scope.Token, StringComparison.Ordinal)
            && string.Equals(stamp.SchoolCode, scope.SchoolCode, StringComparison.Ordinal)
            && string.Equals(stamp.OfficeBinding, scope.OfficeBinding, StringComparison.Ordinal);
    }

    private void OnSessionChanged()
    {
        if (!DropSecretForNewStamp(out bool hadContent))
        {
            return;
        }

        void Publish() => PublishSessionChange(hadContent);
        if (System.Windows.Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(Publish);
            return;
        }

        Publish();
    }

    private bool DropSecretForNewStamp(out bool hadContent)
    {
        hadContent = false;
        SessionStamp? now = ReadStamp();
        lock (_gate)
        {
            if (_closed || now == _observedStamp)
            {
                return false;
            }

            hadContent = _issuedToken is not null || _bindings.Length > 0 || _enrollments.Length > 0;
            _observedStamp = now;
            _issuedToken = null;
            _issuedOffice = string.Empty;
            _issuedExpires = string.Empty;
            Interlocked.Increment(ref _applyGeneration);
            return true;
        }
    }

    private void PublishSessionChange(bool hadContent)
    {
        lock (_gate)
        {
            if (_closed)
            {
                return;
            }

            if (_appliedGeneration != Volatile.Read(ref _applyGeneration))
            {
                _bindings = [];
                _enrollments = [];
            }
        }

        _suspended = [];
        OnPropertyChanged(nameof(Suspended));
        OnPropertyChanged(nameof(ShowSuspensions));
        NotifyIssued();
        NotifyDirectory();
        OnPropertyChanged(nameof(IsDirector));
        RefreshCommands();
        if (hadContent)
        {
            StatusMessage = Text("Offices.SessionChanged");
        }
    }

    private SessionStamp? ReadStamp()
    {
        if (!_session.IsAuthenticated)
        {
            return null;
        }

        try
        {
            PilotSessionState.RequestScope scope = _session.CaptureScope();
            return new SessionStamp(scope.Epoch, scope.Token, scope.SchoolCode, scope.OfficeBinding);
        }
        catch (AuthorizationException)
        {
            return null;
        }
    }

    private bool ResolveDirector()
    {
        if (TryActorRole(out string? role))
        {
            return string.Equals(role, Roles.Directeur, StringComparison.Ordinal);
        }

        return string.Equals(Roles.Normalize(_session.SessionInfo?.Role), Roles.Directeur, StringComparison.Ordinal);
    }

    private bool TryActorRole(out string? role)
    {
        role = null;
        if (_actor is null)
        {
            return false;
        }

        try
        {
            ActorContext current = _actor.Current;
            if (current.Roles.Any(candidate => string.Equals(Roles.Normalize(candidate), Roles.Directeur, StringComparison.Ordinal)))
            {
                role = Roles.Directeur;
                return true;
            }

            role = current.Roles.Select(Roles.Normalize).FirstOrDefault(candidate => candidate is not null);
            return true;
        }
        catch (AuthorizationException)
        {
            return false;
        }
    }

    private bool CanStartRevoke(OfficeBindingRow? row) => !IsBusy && CanRevokeRow(row);

    private bool CanRevokeRow(OfficeBindingRow? row) =>
        ResolveDirector() && row is { CanRevoke: true } && row.BindingId != Guid.Empty;

    private static bool IsAcceptableLabel(string? label)
    {
        if (string.IsNullOrWhiteSpace(label))
        {
            return false;
        }

        string trimmed = label.Trim();
        return trimmed.Length is > 0 and <= MaxOfficeLabelLength && !trimmed.Any(char.IsControl);
    }

    private string LabelProblem(string label) =>
        string.IsNullOrWhiteSpace(label) ? Text("Offices.LabelRequired") : Text("Offices.InvalidInput");

    private string StatusLabel(string status) => status switch
    {
        OfficeBindingStatuses.Active => Text("Offices.Status.Active"),
        OfficeBindingStatuses.Revoked => Text("Offices.Status.Revoked"),
        OfficeBindingStatuses.Suspended => Text("Offices.Status.Suspended"),
        OfficeEnrollmentStatuses.Issued => Text("Offices.Status.Issued"),
        OfficeEnrollmentStatuses.Consumed => Text("Offices.Status.Consumed"),
        _ => Text("Offices.Status.Unknown"),
    };

    private string FormatTimestamp(DateTimeOffset timestamp) =>
        timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm", _localizer.CurrentCulture);

    private string Text(string key) => _localizer.GetString(key);

    private string Text(string key, params object?[] args) => _localizer.GetString(key, args);

    private int CurrentGeneration => Volatile.Read(ref _applyGeneration);

    private void NotifyIssued()
    {
        OnPropertyChanged(nameof(IssuedEnrollmentToken));
        OnPropertyChanged(nameof(HasIssuedEnrollment));
        OnPropertyChanged(nameof(IssuedOfficeText));
        OnPropertyChanged(nameof(IssuedExpiresText));
        CopyIssuedCommand.NotifyCanExecuteChanged();
    }

    private void NotifyDirectory()
    {
        OnPropertyChanged(nameof(Bindings));
        OnPropertyChanged(nameof(Enrollments));
        OnPropertyChanged(nameof(HasBindings));
        OnPropertyChanged(nameof(HasEnrollments));
        _revokeCommand.NotifyCanExecuteChanged();
    }

    private void RefreshCommands()
    {
        LoadSuspensionsCommand.NotifyCanExecuteChanged();
        ReapproveCommand.NotifyCanExecuteChanged();
        _loadCommand.NotifyCanExecuteChanged();
        _issueCommand.NotifyCanExecuteChanged();
        _revokeCommand.NotifyCanExecuteChanged();
        CopyIssuedCommand.NotifyCanExecuteChanged();
    }

    private readonly record struct SessionStamp(long Epoch, string? Token, string? SchoolCode, string? OfficeBinding);
}
