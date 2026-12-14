using System.Net.Http;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Common;

namespace Pencil2.App.StudentProfile;

/// <summary>
/// Server read path for the student profile header and academic trajectory.
/// Sensitive profile tabs stay unloaded. Register this only from the pilot composition override.
/// </summary>
public interface IStudentProfileRemoteSource
{
    bool IsRemote { get; }

    Task<StudentProfileOverviewResponse> GetOverviewAsync(
        string studentCode,
        string schoolYear,
        string cycleCode,
        CancellationToken ct = default);
}

public sealed class PilotStudentProfileRemoteSource(PilotSessionState session) : IStudentProfileRemoteSource, IDisposable
{
    private readonly PilotSessionState _session = session ?? throw new ArgumentNullException(nameof(session));
    private readonly Lock _gate = new();
    private HttpClient? _http;
    private Uri? _baseUri;

    public bool IsRemote => _session.IsPilotMode;

    public async Task<StudentProfileOverviewResponse> GetOverviewAsync(
        string studentCode,
        string schoolYear,
        string cycleCode,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(studentCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentException.ThrowIfNullOrWhiteSpace(cycleCode);
        PilotSessionState.RequestScope scope = _session.CaptureScope();
        EnsureScope(scope.CycleCode, scope.SchoolYear, cycleCode, schoolYear);
        StudentProfileOverviewResponse response = await _session.ExecuteAsync(
            scope,
            (pilot, token) => Bind(pilot).GetProfileOverviewAsync(studentCode, schoolYear, token),
            ct).ConfigureAwait(false);
        EnsureScope(response.CycleCode, response.SchoolYear, cycleCode, schoolYear);
        if (!string.Equals(response.StudentCode, studentCode.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            throw new BusinessRuleException("استجابة الخادم لا تطابق رمز التلميذ المطلوب.", "PILOT_SCOPE_MISMATCH");
        }

        return response;
    }

    private static void EnsureScope(string? responseCycle, string? responseYear, string cycleCode, string schoolYear)
    {
        if (!string.Equals(responseCycle, cycleCode.Trim(), StringComparison.Ordinal)
            || !string.Equals(responseYear, schoolYear.Trim(), StringComparison.Ordinal))
        {
            throw new BusinessRuleException("نطاق سنة الجلسة أو السلك التعليمي لا يطابق الطلب.");
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _http?.Dispose();
            _http = null;
            _baseUri = null;
        }
    }

    private StudentReadSliceHttpClient Bind(IPencil2PilotClient pilot)
    {
        Uri baseUri = _session.ServerBaseUri
            ?? throw new InvalidOperationException("The server address is not configured.");
        lock (_gate)
        {
            if (_http is null || _baseUri is null || !UriMatches(_baseUri, baseUri))
            {
                _http?.Dispose();
                _http = new HttpClient(PilotTransport.CreateHandler(_session.Options))
                {
                    BaseAddress = baseUri,
                    Timeout = TimeSpan.FromSeconds(_session.Options.RequestTimeoutSeconds),
                };
                _baseUri = baseUri;
            }

            return new StudentReadSliceHttpClient(_http)
            {
                SessionToken = pilot.SessionToken,
                SchoolCode = pilot.SchoolCode,
                ActiveCycleCode = pilot.ActiveCycleCode,
                SelectedSchoolYear = pilot.SelectedSchoolYear,
                AppVersion = string.IsNullOrWhiteSpace(pilot.AppVersion) ? Pencil2.App.Services.ServerPilotOptions.ResolveClientAppVersion() : pilot.AppVersion,
            };
        }
    }

    private static bool UriMatches(Uri left, Uri right) =>
        Uri.Compare(left, right, UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.SafeUnescaped, StringComparison.OrdinalIgnoreCase) == 0;
}
