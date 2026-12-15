using System.Net.Http;
using Pencil2.Application.Auth;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Common;

namespace Pencil2.App.Services.Pilot;

/// <summary>
/// Read-only teachers list and staff attendance screen gateway.
/// Refuses a call that lacks an authenticated session, education cycle, session school year, or page grant.
/// It never reads SQLite.
/// </summary>
/// <remarks>
/// Parent registration (do not add this from local composition). Inside <c>AddPencil2PilotOverrides</c>:
/// <code>
/// services.AddSingleton&lt;ITeachersStaffAttendanceScreenGateway, TeachersStaffAttendanceScreenGateway&gt;();
/// </code>
/// <see cref="PilotModuleAvailability"/> must also allow <c>teachers-list</c> and <c>staff-attendance</c>.
/// <c>TeachersViewModel</c> and <c>StaffAttendanceViewModel</c> take optional
/// <see cref="PilotSessionState"/> and <see cref="ITeachersStaffAttendanceScreenGateway"/> parameters;
/// <c>ActivatorUtilities</c> injects them when they are registered. Do not add methods to
/// <see cref="IPencil2PilotClient"/>.
/// </remarks>
public interface ITeachersStaffAttendanceScreenGateway
{
    Task<TeachersListPageResponse> ListTeachersAsync(
        string schoolYear,
        string? search,
        int page,
        int pageSize,
        CancellationToken ct = default);

    Task<StaffAttendanceScreenResponse> LoadStaffAttendanceAsync(
        string schoolYear,
        DateOnly attendanceDate,
        CancellationToken ct = default);
}

public sealed class TeachersStaffAttendanceScreenGateway : ITeachersStaffAttendanceScreenGateway, IDisposable
{
    private readonly PilotSessionState _sessionState;
    private readonly Func<Uri, ITeachersStaffAttendanceScreenClient> _clientFactory;
    private readonly Dictionary<string, ITeachersStaffAttendanceScreenClient> _clients = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _gate = new();
    private bool _disposed;

    public TeachersStaffAttendanceScreenGateway(
        PilotSessionState sessionState,
        Func<Uri, ITeachersStaffAttendanceScreenClient>? clientFactory = null)
    {
        _sessionState = sessionState ?? throw new ArgumentNullException(nameof(sessionState));
        _clientFactory = clientFactory ?? CreateHttpClient;
    }

    public Task<TeachersListPageResponse> ListTeachersAsync(
        string schoolYear,
        string? search,
        int page,
        int pageSize,
        CancellationToken ct = default)
    {
        string year = RequireDestination(schoolYear, TeachersStaffAttendanceScreenClient.TeachersListPageId);
        return _sessionState.ExecuteAsync(async (client, token) =>
        {
            ITeachersStaffAttendanceScreenClient screen = GetScreenClient(client);
            TeachersListPageResponse response = await screen
                .GetTeachersListAsync(year, search, page, pageSize, token)
                .ConfigureAwait(false);
            EnsureScope(response.CycleCode, response.SchoolYear, client, year);
            return response;
        }, ct);
    }

    public Task<StaffAttendanceScreenResponse> LoadStaffAttendanceAsync(
        string schoolYear,
        DateOnly attendanceDate,
        CancellationToken ct = default)
    {
        string year = RequireDestination(schoolYear, TeachersStaffAttendanceScreenClient.StaffAttendancePageId);
        return _sessionState.ExecuteAsync(async (client, token) =>
        {
            ITeachersStaffAttendanceScreenClient screen = GetScreenClient(client);
            StaffAttendanceScreenResponse response = await screen
                .GetStaffAttendanceScreenAsync(year, attendanceDate, token)
                .ConfigureAwait(false);
            EnsureScope(response.CycleCode, response.SchoolYear, client, year);
            if (response.Date != attendanceDate)
            {
                throw new BusinessRuleException(
                    "استجابة الخادم لا تطابق تاريخ الحضور المطلوب.",
                    "PILOT_SCOPE_MISMATCH");
            }

            return response;
        }, ct);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        List<ITeachersStaffAttendanceScreenClient> clients;
        lock (_gate)
        {
            clients = [.. _clients.Values];
            _clients.Clear();
        }

        foreach (ITeachersStaffAttendanceScreenClient client in clients)
        {
            if (client is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }
    }

    private string RequireDestination(string schoolYear, string pageId)
    {
        if (!_sessionState.IsPilotMode)
        {
            throw new BusinessRuleException("وضع الخادم غير مفعّل.", "PILOT_DISABLED");
        }

        if (string.IsNullOrWhiteSpace(schoolYear))
        {
            throw new BusinessRuleException("السنة الدراسية مطلوبة.", "SCHOOL_YEAR_REQUIRED");
        }

        string year = schoolYear.Trim();
        var client = _sessionState.RequireClient();
        if (string.IsNullOrWhiteSpace(client.ActiveCycleCode))
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.CycleRequired,
                AcademicWriteGuard.DefaultCycleRequiredReason);
        }

        string? selectedYear = client.SelectedSchoolYear?.Trim();
        if (!string.Equals(selectedYear, year, StringComparison.Ordinal))
        {
            throw new BusinessRuleException(
                "السنة الدراسية لا تطابق سنة الجلسة.",
                AcademicWriteGuardErrorCodes.NonCurrentYear);
        }

        SettingsBootstrapResponse? bootstrap = _sessionState.Bootstrap;
        if (bootstrap is null)
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.AuthRequired,
                "يجب تحديث جلسة الخادم قبل عرض هذه الصفحة.");
        }

        string normalized = PageAccess.NormalizePageKey(pageId);
        bool allowed = bootstrap.AllowedPages.Any(page =>
            string.Equals(PageAccess.NormalizePageKey(page), normalized, StringComparison.OrdinalIgnoreCase));
        if (!allowed)
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.Forbidden,
                AcademicWriteGuard.DefaultForbiddenReason);
        }

        return year;
    }

    private static void EnsureScope(
        string? responseCycle,
        string? responseYear,
        IPencil2PilotClient client,
        string requestedYear)
    {
        if (!string.Equals(responseCycle?.Trim(), client.ActiveCycleCode?.Trim(), StringComparison.Ordinal)
            || !string.Equals(responseYear?.Trim(), requestedYear, StringComparison.Ordinal))
        {
            throw new BusinessRuleException(
                "استجابة الخادم لا تطابق السلك التعليمي أو السنة الدراسية للجلسة.",
                "PILOT_SCOPE_MISMATCH");
        }
    }

    private ITeachersStaffAttendanceScreenClient GetScreenClient(IPencil2PilotClient pilot)
    {
        Uri? baseUri = _sessionState.ServerBaseUri;
        if (baseUri is null)
        {
            throw new BusinessRuleException("عنوان خادم الجلسة غير معروف.", "PILOT_SERVER_URI_REQUIRED");
        }

        string key = baseUri.AbsoluteUri;
        ITeachersStaffAttendanceScreenClient screen;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_clients.TryGetValue(key, out screen!))
            {
                screen = _clientFactory(baseUri);
                _clients[key] = screen;
            }
        }

        screen.SessionToken = pilot.SessionToken;
        screen.SchoolCode = pilot.SchoolCode;
        screen.ActiveCycleCode = pilot.ActiveCycleCode;
        screen.SelectedSchoolYear = pilot.SelectedSchoolYear;
        screen.AppVersion = pilot.AppVersion;
        return screen;
    }

    private TeachersStaffAttendanceScreenClient CreateHttpClient(Uri serverUri)
    {
        HttpClient httpClient = new(PilotTransport.CreateHandler(_sessionState.Options))
        {
            BaseAddress = serverUri,
            Timeout = TimeSpan.FromSeconds(Math.Clamp(_sessionState.Options.RequestTimeoutSeconds, 5, 120)),
        };
        return new TeachersStaffAttendanceScreenClient(httpClient);
    }
}
