using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using Pencil2.Application.Auth;
using Pencil2.Contracts;
using Pencil2.Domain.Common;
using Serilog;

namespace Pencil2.App.Common.Documents;

public sealed class DocumentOutputService : ObservableObject, IDocumentOutputService, IDocumentPreviewPresentation, IDisposable
{
    internal const int MaxPdfBytes = 64 * 1024 * 1024;
    internal const int MaxInputItems = 2000;
    internal const int MaxInputCharacters = 400_000;
    private readonly SessionContext _sessionContext;
    private readonly ISessionSwitchGate? _switchGate;
    private readonly Func<SchoolSessionIdentity?>? _currentSchool;
    private readonly DirectorLicenseDocumentGate? _directorLicenseGate;
    private readonly List<PendingStageCleanup> _pendingCleanup = [];
    private PdfPreviewView? _preview;
    private bool _isPreviewVisible;
    private long _ownerGeneration;

    /// <param name="currentSchool">
    /// Optional active-session school identity source (wave-3 batch 08). When
    /// supplied, a preview request pinned to another school is refused at
    /// admission and any open preview from that school is closed (T15). Null
    /// preserves the single-school behavior (generation-based closing only).
    /// </param>
    /// <param name="directorLicenseGate">
    /// Optional opt-in connected-verification gate (director personal
    /// licence, V15/V30). When enabled, admission additionally requires a
    /// fresh server round-trip before the document is shown, the preview
    /// re-verifies at PDF save time, and its browser temp files are scoped
    /// per school/user/access-generation. Null or disabled preserves the
    /// existing local-pin behavior exactly.
    /// </param>
    public DocumentOutputService(
        SessionContext sessionContext,
        ISessionSwitchGate? switchGate = null,
        Func<SchoolSessionIdentity?>? currentSchool = null,
        DirectorLicenseDocumentGate? directorLicenseGate = null)
    {
        _sessionContext = sessionContext;
        _switchGate = switchGate;
        _currentSchool = currentSchool;
        _directorLicenseGate = directorLicenseGate?.WithCurrentSchoolProvider(currentSchool);
        _sessionContext.Changed += OwnerChanged;
    }

    public object? ActivePreview => _preview;
    public bool IsPreviewVisible
    {
        get => _isPreviewVisible;
        private set => SetProperty(ref _isPreviewVisible, value);
    }

    public async Task<PreviewAdmission> TryOpenPreviewAsync(PdfPreviewRequest request, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return PreviewAdmission.Cancelled;
        }

        if (_switchGate is { IsPreparing: true })
        {
            throw new BusinessRuleException(
                "انتظر اكتمال تغيير السنة الدراسية أو السلك التعليمي قبل فتح الوثيقة.",
                AcademicWriteGuardErrorCodes.DestinationSwitching);
        }

        // Connected verification (V15/V30): only an enabled gate changes
        // behavior, and the fresh server round-trip runs before any UI
        // marshaling so the document is never delivered on a cached allow.
        // A definitive refusal also closes any preview already open.
        if (_directorLicenseGate is { IsEnabled: true })
        {
            try
            {
                await _directorLicenseGate.RequireFreshAsync(request.Metadata, cancellationToken).ConfigureAwait(false);
            }
            catch (BusinessRuleException)
            {
                BeginClose();
                throw;
            }
        }

        var app = System.Windows.Application.Current
            ?? throw new InvalidOperationException("PDF preview requires the application window.");
        if (!app.Dispatcher.CheckAccess())
        {
            return await app.Dispatcher.InvokeAsync(() => TryOpenPreviewAsync(request, cancellationToken)).Task.Unwrap().ConfigureAwait(false);
        }

        // Tenant admission (T15): a request captured under another school (or
        // under a session that has since ended) is never opened, even when no
        // preview is currently shown; an open preview from that school closes.
        if (_currentSchool is not null
            && !DocumentTenantGuard.IsCurrent(request.Metadata, _currentSchool()))
        {
            _preview?.BeginClose();
            return PreviewAdmission.Cancelled;
        }
        if (_preview is { } existing)
        {
            if (_ownerGeneration != _sessionContext.Generation)
            {
                existing.BeginClose();
            }
            if (existing.IsClosing)
            {
                return PreviewAdmission.Closing;
            }
            IsPreviewVisible = true;
            existing.ActivateExisting();
            return PreviewAdmission.AlreadyOpen;
        }
        CheckInputSize(request.InputSize);
        Window owner = app.MainWindow ?? throw new InvalidOperationException("PDF preview requires the main window.");
        CleanupPending();
        _ownerGeneration = _sessionContext.Generation;
        string? tempScopeHash = _directorLicenseGate?.GetTempScopeHash(
            request.Metadata, _sessionContext.Current?.Id);
        var preview = new PdfPreviewView(
            request,
            owner,
            cleanup =>
            {
                _pendingCleanup.Add(cleanup);
                StagingCleanupJournal.Remember(cleanup);
            },
            directorLicenseGate: _directorLicenseGate,
            tempScopeHash: tempScopeHash);
        _preview = preview;
        preview.CloseRequested += () => IsPreviewVisible = false;
        preview.Released += () =>
        {
            if (ReferenceEquals(_preview, preview))
            {
                _preview = null;
                IsPreviewVisible = false;
                OnPropertyChanged(nameof(ActivePreview));
            }
        };
        OnPropertyChanged(nameof(ActivePreview));
        IsPreviewVisible = true;
        preview.Start();
        return PreviewAdmission.Accepted;
    }

    public async Task CloseAsync()
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess())
        {
            await dispatcher.InvokeAsync(CloseAsync).Task.Unwrap().ConfigureAwait(false);
            return;
        }
        if (_preview is { } preview)
        {
            try
            {
                await preview.RequestCloseAsync().WaitAsync(TimeSpan.FromSeconds(15)).ConfigureAwait(true);
            }
            catch (TimeoutException)
            {
                Log.Warning("PDF shutdown remains pending; admission stays closed.");
            }
        }
        CleanupPending();
    }

    public void BeginClose()
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(new Action(BeginClose));
            return;
        }
        _preview?.BeginClose();
    }

    private void OwnerChanged()
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted)
        {
            return;
        }
        if (dispatcher.CheckAccess())
        {
            ClosePreviousOwner();
        }
        else
        {
            dispatcher.BeginInvoke(new Action(ClosePreviousOwner));
        }
    }

    private void ClosePreviousOwner()
    {
        if (_ownerGeneration != _sessionContext.Generation)
        {
            BeginClose();
        }
    }

    private void CleanupPending()
    {
        StagingCleanupJournal.RetryPending();
        foreach (PendingStageCleanup cleanup in _pendingCleanup.Take(20).ToArray())
        {
            if (cleanup.TryCleanup())
            {
                _pendingCleanup.Remove(cleanup);
            }
        }
        try
        {
            BrowserProfileLease.CleanupInactive();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Log.Warning("PDF profile cleanup deferred: {FailureType}", error.GetType().Name);
        }
    }

    internal static void CheckInputSize(PdfInputSize size)
    {
        if (size.Items > MaxInputItems || size.TextCharacters > MaxInputCharacters)
        {
            throw new DocumentOutputLimitException();
        }
    }

    public void Dispose()
    {
        _sessionContext.Changed -= OwnerChanged;
        GC.SuppressFinalize(this);
    }
}
