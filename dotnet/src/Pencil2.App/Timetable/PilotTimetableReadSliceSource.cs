using System.Net;
using System.Net.Http;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.Application.Auth;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Common;

namespace Pencil2.App.Timetable;

/// <summary>
/// Opt-in Pilot adapter that loads scoped timetable activities in a single screen-level
/// server request while enforcing active cycle, session school year, and page permissions.
/// Never opens local SQLite.
/// </summary>
/// <remarks>
/// Parent registration hook inside <c>AppComposition.AddPencil2PilotOverrides</c>:
/// <code>
/// services.AddSingleton&lt;ITimetableReadSliceSource, PilotTimetableReadSliceSource&gt;();
/// services.AddTransient&lt;ITimetableQuery, PilotTimetableQuery&gt;();
/// </code>
/// </remarks>
public sealed class PilotTimetableReadSliceSource : ITimetableReadSliceSource, IDisposable
{
    private readonly PilotSessionState _sessionState;
    private readonly Func<Uri, ITimetableReadSliceClient> _clientFactory;
    private readonly List<HttpClient> _ownedHttpClients = [];
    private readonly Dictionary<string, ITimetableReadSliceClient> _clients = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _gate = new();
    private bool _disposed;

    public PilotTimetableReadSliceSource(
        PilotSessionState sessionState,
        Func<Uri, ITimetableReadSliceClient>? clientFactory = null)
    {
        _sessionState = sessionState ?? throw new ArgumentNullException(nameof(sessionState));
        _clientFactory = clientFactory ?? CreateDefaultClient;
    }

    public bool IsRemote => _sessionState.IsPilotMode;

    public bool CanReadRoomScope =>
        IsRemote
        && _sessionState.IsAuthenticated
        && _sessionState.Bootstrap is { SupportsTimetableRoomScope: true } bootstrap
        && IsPageAllowed(bootstrap, "timetable")
        && IsPageAllowed(bootstrap, "timetable-rooms");

    public async Task<TimetableReadScreenResponse> LoadScreenAsync(
        string schoolYear,
        string cycleCode,
        string viewKind,
        string? key,
        bool autoSelectDefault = false,
        CancellationToken ct = default)
    {
        if (!IsRemote)
        {
            throw new BusinessRuleException("وضع الخادم المركزي غير مفعّل.", "PILOT_DISABLED");
        }

        if (string.IsNullOrWhiteSpace(schoolYear))
        {
            throw new BusinessRuleException("السنة الدراسية مطلوبة.", "SCHOOL_YEAR_REQUIRED");
        }

        if (string.IsNullOrWhiteSpace(cycleCode))
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.CycleRequired,
                AcademicWriteGuard.DefaultCycleRequiredReason);
        }

        string normalizedView = NormalizeViewKind(viewKind);
        string trimmedYear = schoolYear.Trim();
        string trimmedCycle = cycleCode.Trim();
        string? trimmedKey = string.IsNullOrWhiteSpace(key) ? null : key.Trim();

        IPencil2PilotClient pilotClient = _sessionState.RequireClient();
        if (!string.Equals(pilotClient.ActiveCycleCode?.Trim(), trimmedCycle, StringComparison.Ordinal))
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.CycleRequired,
                AcademicWriteGuard.DefaultCycleRequiredReason);
        }

        if (!string.Equals(pilotClient.SelectedSchoolYear?.Trim(), trimmedYear, StringComparison.Ordinal))
        {
            throw new BusinessRuleException(
                "السنة الدراسية المطلوبة لا تطابق سنة الجلسة.",
                AcademicWriteGuardErrorCodes.NonCurrentYear);
        }

        EnforcePagePermissions(normalizedView);

        string? sessionToken = pilotClient.SessionToken;
        TimetableReadSliceCallScope scope = new(
            sessionToken,
            trimmedCycle,
            trimmedYear,
            string.IsNullOrWhiteSpace(pilotClient.AppVersion) ? Pencil2.App.Services.ServerPilotOptions.ResolveClientAppVersion() : pilotClient.AppVersion)
        {
            SchoolCode = pilotClient.SchoolCode,
        };

        ITimetableReadSliceClient sliceClient = GetOrCreateSliceClient();

        TimetableReadScreenResponse response;
        try
        {
            response = await _sessionState.ExecuteAsync(
                (_, token) => sliceClient.GetScreenAsync(
                    trimmedYear,
                    normalizedView,
                    trimmedKey,
                    scope,
                    autoSelectDefault,
                    token),
                ct).ConfigureAwait(false);
        }
        catch (Pencil2ApiException apiEx) when (apiEx.StatusCode == HttpStatusCode.Unauthorized)
        {
            _sessionState.NotifyUnauthorized(sessionToken);
            throw;
        }

        if (!string.Equals(response.CycleCode, trimmedCycle, StringComparison.Ordinal)
            || !string.Equals(response.SchoolYear, trimmedYear, StringComparison.Ordinal)
            || !string.Equals(response.ViewKind, normalizedView, StringComparison.Ordinal))
        {
            throw new BusinessRuleException(
                "استجابة الخادم لا تطابق نطاق العرض أو السلك التعليمي أو سنة الجلسة.",
                "PILOT_SCOPE_MISMATCH");
        }

        return response;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        List<HttpClient> httpClients;
        List<ITimetableReadSliceClient> sliceClients;
        lock (_gate)
        {
            httpClients = [.. _ownedHttpClients];
            _ownedHttpClients.Clear();
            sliceClients = [.. _clients.Values];
            _clients.Clear();
        }

        foreach (ITimetableReadSliceClient client in sliceClients)
        {
            if (client is TimetableReadSliceHttpClient httpSliceClient)
            {
                httpSliceClient.ConfigVersionChanged -= _sessionState.ObserveConfigVersion;
            }

            if (client is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }

        foreach (HttpClient httpClient in httpClients)
        {
            httpClient.Dispose();
        }
    }

    private void EnforcePagePermissions(string normalizedView)
    {
        SettingsBootstrapResponse? bootstrap = _sessionState.Bootstrap;
        if (string.Equals(normalizedView, TimetableReadScopeKinds.Room, StringComparison.Ordinal))
        {
            if (bootstrap is null || !bootstrap.SupportsTimetableRoomScope)
            {
                throw new BusinessRuleException(
                    "عرض استعمال الزمن حسب القاعة غير مدعوم على هذا الخادم.",
                    "PILOT_TIMETABLE_SCOPE_NOT_SUPPORTED");
            }

            if (!IsPageAllowed(bootstrap, "timetable") || !IsPageAllowed(bootstrap, "timetable-rooms"))
            {
                throw new AuthorizationException(
                    AuthorizationErrorCodes.Forbidden,
                    AcademicWriteGuard.DefaultForbiddenReason);
            }

            return;
        }

        if (bootstrap is null)
        {
            return;
        }

        string requiredSubPage = string.Equals(normalizedView, TimetableReadScopeKinds.Teacher, StringComparison.Ordinal)
            ? "timetable-teachers"
            : "timetable-students";

        if (!IsPageAllowed(bootstrap, "timetable") || !IsPageAllowed(bootstrap, requiredSubPage))
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.Forbidden,
                AcademicWriteGuard.DefaultForbiddenReason);
        }
    }

    private static bool IsPageAllowed(SettingsBootstrapResponse bootstrap, string pageKey)
    {
        string normalized = PageAccess.NormalizePageKey(pageKey);
        return bootstrap.AllowedPages.Any(page =>
            string.Equals(PageAccess.NormalizePageKey(page), normalized, StringComparison.OrdinalIgnoreCase));
    }

    private static string NormalizeViewKind(string viewKind)
    {
        if (string.Equals(viewKind?.Trim(), TimetableReadScopeKinds.Teacher, StringComparison.OrdinalIgnoreCase))
        {
            return TimetableReadScopeKinds.Teacher;
        }

        if (string.Equals(viewKind?.Trim(), TimetableReadScopeKinds.Section, StringComparison.OrdinalIgnoreCase)
            || string.Equals(viewKind?.Trim(), "class", StringComparison.OrdinalIgnoreCase))
        {
            return TimetableReadScopeKinds.Section;
        }

        if (string.Equals(viewKind?.Trim(), TimetableReadScopeKinds.Room, StringComparison.OrdinalIgnoreCase))
        {
            return TimetableReadScopeKinds.Room;
        }

        throw new BusinessRuleException("نوع عرض استعمال الزمن غير مدعوم.", "PILOT_TIMETABLE_SCOPE_NOT_SUPPORTED");
    }

    private ITimetableReadSliceClient GetOrCreateSliceClient()
    {
        Uri baseUri = _sessionState.ServerBaseUri
            ?? throw new BusinessRuleException("عنوان خادم الجلسة غير معروف.", "PILOT_SERVER_URI_REQUIRED");

        string cacheKey = baseUri.AbsoluteUri;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_clients.TryGetValue(cacheKey, out ITimetableReadSliceClient? existing))
            {
                existing = _clientFactory(baseUri);
                if (existing is TimetableReadSliceHttpClient httpSliceClient)
                {
                    httpSliceClient.ConfigVersionChanged += _sessionState.ObserveConfigVersion;
                }

                _clients[cacheKey] = existing;
            }

            return existing;
        }
    }

    private TimetableReadSliceHttpClient CreateDefaultClient(Uri serverUri)
    {
        HttpClient httpClient = new(PilotTransport.CreateHandler(_sessionState.Options))
        {
            BaseAddress = serverUri,
            Timeout = TimeSpan.FromSeconds(Math.Clamp(_sessionState.Options.RequestTimeoutSeconds, 5, 120)),
        };

        lock (_gate)
        {
            _ownedHttpClients.Add(httpClient);
        }

        return new TimetableReadSliceHttpClient(httpClient);
    }
}
