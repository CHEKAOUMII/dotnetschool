using System.Net;
using System.Net.Http;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.Application.Auth;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Common;

namespace Pencil2.App.Correspondence;

/// <summary>
/// Opt-in server-backed correspondence gateway used when Pilot mode is active.
/// </summary>
public interface ICorrespondencePilotReader
{
    bool SupportsWrites => false;

    Task<CorrespondenceListResponse> ListLettersAsync(
        string schoolYear,
        CancellationToken ct = default);

    Task<long> SaveLetterAsync(
        CorrespondenceLetter letter,
        CancellationToken ct = default) => throw new NotSupportedException();

    Task<IReadOnlyList<long>> SaveBatchAsync(
        IReadOnlyList<CorrespondenceLetter> letters,
        CancellationToken ct = default) => throw new NotSupportedException();

    Task MarkPrintedAsync(
        long id,
        string schoolYear,
        CancellationToken ct = default) => throw new NotSupportedException();

    Task MarkPrintedBatchAsync(
        string schoolYear,
        IReadOnlyList<long> ids,
        CancellationToken ct = default) => throw new NotSupportedException();
}

/// <summary>
/// Reads correspondence history from <c>GET /api/v1/correspondence/letters</c>
/// using the active <see cref="PilotSessionState"/> scope without touching local SQLite.
/// </summary>
public sealed class PilotCorrespondenceReader : ICorrespondencePilotReader, IDisposable
{
    private readonly PilotSessionState _sessionState;
    private readonly PilotIdempotentOperationRunner _operations;
    private readonly Func<Uri, HttpClient>? _httpClientFactory;
    private readonly object _sync = new();
    private readonly List<HttpClient> _ownedHttpClients = [];

    private Uri? _clientBaseUri;
    private CorrespondenceReadHttpClient? _client;
    private bool _disposed;

    public bool SupportsWrites => true;

    public PilotCorrespondenceReader(
        PilotSessionState sessionState,
        Func<Uri, HttpClient>? httpClientFactory = null,
        PilotIdempotentOperationRunner? operations = null)
    {
        _sessionState = sessionState ?? throw new ArgumentNullException(nameof(sessionState));
        _httpClientFactory = httpClientFactory;
        _operations = operations ?? new PilotIdempotentOperationRunner();
    }

    public async Task<CorrespondenceListResponse> ListLettersAsync(
        string schoolYear,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);

        string trimmedYear = schoolYear.Trim();
        IPencil2PilotClient pilotClient = _sessionState.RequireClient();
        Uri baseUri = _sessionState.ServerBaseUri
            ?? throw new AuthorizationException(AuthorizationErrorCodes.AuthRequired, string.Empty);

        string? capturedToken = pilotClient.SessionToken;
        string? capturedCycle = pilotClient.ActiveCycleCode;
        string? capturedYear = pilotClient.SelectedSchoolYear;
        string appVersion = pilotClient.AppVersion;

        CorrespondenceCallScope scope = new(capturedToken, capturedCycle, capturedYear, appVersion);
        CorrespondenceReadHttpClient httpClient = GetOrCreateClient(baseUri);

        CorrespondenceListResponse response;
        try
        {
            response = await httpClient.ListLettersAsync(trimmedYear, scope, ct).ConfigureAwait(false);
        }
        catch (Pencil2ApiException apiEx) when (IsSessionInvalidation(apiEx))
        {
            _sessionState.NotifyUnauthorized(capturedToken);
            throw;
        }
        finally
        {
            if (httpClient.HasObservedConfigVersion)
            {
                _sessionState.ObserveConfigVersion(httpClient.LastObservedConfigVersion);
            }
        }

        if (!string.Equals(pilotClient.SessionToken, capturedToken, StringComparison.Ordinal)
            || !string.Equals(pilotClient.ActiveCycleCode, capturedCycle, StringComparison.Ordinal)
            || !string.Equals(pilotClient.SelectedSchoolYear, capturedYear, StringComparison.Ordinal))
        {
            throw new BusinessRuleException(
                "تغيرت الجلسة أو الوجهة الدراسية؛ أعد تحميل البيانات.",
                AcademicWriteGuardErrorCodes.NonCurrentYear);
        }

        if (!string.Equals(response.SchoolYear, trimmedYear, StringComparison.Ordinal)
            || (!string.IsNullOrWhiteSpace(capturedCycle)
                && !string.Equals(response.CycleCode, capturedCycle.Trim(), StringComparison.Ordinal)))
        {
            throw new BusinessRuleException(
                "تغيرت الجلسة أو الوجهة الدراسية؛ أعد تحميل البيانات.",
                AcademicWriteGuardErrorCodes.NonCurrentYear);
        }

        return response;
    }

    public async Task<long> SaveLetterAsync(CorrespondenceLetter letter, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(letter);
        SaveCorrespondenceLetterResponse response = await ExecuteWriteAsync(
            "correspondence.save",
            letter.SchoolYear,
            letter,
            (http, scope, opId, token) => http.SaveLetterAsync(letter, scope, opId, token),
            ct).ConfigureAwait(false);
        return response.Id;
    }

    public async Task<IReadOnlyList<long>> SaveBatchAsync(
        IReadOnlyList<CorrespondenceLetter> letters, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(letters);
        string year = letters.Count > 0 && !string.IsNullOrWhiteSpace(letters[0].SchoolYear)
            ? letters[0].SchoolYear
            : _sessionState.RequireClient().SelectedSchoolYear
                ?? string.Empty;
        SaveCorrespondenceBatchResponse response = await ExecuteWriteAsync(
            "correspondence.save-batch",
            year,
            letters,
            (http, scope, opId, token) => http.SaveBatchAsync(letters, scope, opId, token),
            ct).ConfigureAwait(false);
        return response.Ids;
    }

    public async Task MarkPrintedAsync(long id, string schoolYear, CancellationToken ct = default)
    {
        await ExecuteWriteAsync(
            "correspondence.mark-printed",
            schoolYear,
            new { id, schoolYear },
            (http, scope, opId, token) => http.MarkPrintedAsync(id, schoolYear, scope, opId, token),
            ct).ConfigureAwait(false);
    }

    public async Task MarkPrintedBatchAsync(string schoolYear, IReadOnlyList<long> ids, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        MarkCorrespondencePrintedBatchRequest request = new(schoolYear, ids);
        await ExecuteWriteAsync(
            "correspondence.mark-printed-batch",
            schoolYear,
            request,
            (http, scope, opId, token) => http.MarkPrintedBatchAsync(request, scope, opId, token),
            ct).ConfigureAwait(false);
    }

    private Task<TResponse> ExecuteWriteAsync<TPayload, TResponse>(
        string operationKey,
        string schoolYear,
        TPayload payload,
        Func<CorrespondenceReadHttpClient, CorrespondenceCallScope, string, CancellationToken, Task<TResponse>> call,
        CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        IPencil2PilotClient pilotClient = _sessionState.RequireClient();
        Uri baseUri = _sessionState.ServerBaseUri
            ?? throw new AuthorizationException(AuthorizationErrorCodes.AuthRequired, string.Empty);

        string? capturedToken = pilotClient.SessionToken;
        string? capturedCycle = pilotClient.ActiveCycleCode;
        string? capturedYear = pilotClient.SelectedSchoolYear;
        CorrespondenceCallScope scope = new(capturedToken, capturedCycle, capturedYear, pilotClient.AppVersion);
        CorrespondenceReadHttpClient httpClient = GetOrCreateClient(baseUri);

        return _operations.ExecuteAsync(
            operationKey,
            capturedCycle ?? string.Empty,
            string.IsNullOrWhiteSpace(schoolYear) ? (capturedYear ?? string.Empty) : schoolYear.Trim(),
            payload,
            async (operationId, token) =>
            {
                try
                {
                    return await call(httpClient, scope, operationId, token).ConfigureAwait(false);
                }
                catch (Pencil2ApiException apiEx) when (IsSessionInvalidation(apiEx))
                {
                    _sessionState.NotifyUnauthorized(capturedToken);
                    throw;
                }
                finally
                {
                    if (httpClient.HasObservedConfigVersion)
                    {
                        _sessionState.ObserveConfigVersion(httpClient.LastObservedConfigVersion);
                    }
                }
            },
            ct);
    }

    private CorrespondenceReadHttpClient GetOrCreateClient(Uri baseUri)
    {
        lock (_sync)
        {
            if (_client is not null
                && _clientBaseUri is not null
                && Uri.Compare(
                    _clientBaseUri,
                    baseUri,
                    UriComponents.SchemeAndServer | UriComponents.Path,
                    UriFormat.SafeUnescaped,
                    StringComparison.OrdinalIgnoreCase) == 0)
            {
                return _client;
            }

            HttpClient httpClient;
            if (_httpClientFactory is not null)
            {
                httpClient = _httpClientFactory(baseUri);
            }
            else
            {
                httpClient = new HttpClient(PilotTransport.CreateHandler(_sessionState.Options))
                {
                    BaseAddress = baseUri,
                    Timeout = TimeSpan.FromSeconds(_sessionState.Options.RequestTimeoutSeconds),
                };
            }

            _ownedHttpClients.Add(httpClient);
            _client = new CorrespondenceReadHttpClient(httpClient);
            _clientBaseUri = baseUri;
            return _client;
        }
    }

    private static bool IsSessionInvalidation(Pencil2ApiException apiEx) =>
        apiEx.StatusCode == HttpStatusCode.Unauthorized
        && (string.Equals(apiEx.ErrorCode, "UNAUTHENTICATED", StringComparison.OrdinalIgnoreCase)
            || string.Equals(apiEx.ErrorCode, "ACCOUNT_DISABLED", StringComparison.OrdinalIgnoreCase)
            || string.Equals(apiEx.ErrorCode, AuthorizationErrorCodes.AuthRequired, StringComparison.OrdinalIgnoreCase));

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        List<HttpClient> toDispose;
        lock (_sync)
        {
            toDispose = [.. _ownedHttpClients];
            _ownedHttpClients.Clear();
            _client = null;
        }

        foreach (HttpClient client in toDispose)
        {
            client.Dispose();
        }
    }
}
