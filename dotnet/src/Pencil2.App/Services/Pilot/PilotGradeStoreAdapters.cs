using System.Net;
using System.Net.Http;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.Application.Auth;
using Pencil2.Application.Grades;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;

namespace Pencil2.App.Services.Pilot;

/// <summary>HTTPS-backed grade-store adapter for editable grade sheets.</summary>
public sealed class PilotGradeStore : IGradeStore, IDisposable
{
    private readonly PilotGradeStoreGateway _gateway;

    [ActivatorUtilitiesConstructor]
    public PilotGradeStore(
        PilotSessionState sessionState,
        PilotIdempotentOperationRunner idempotency)
        : this(new PilotGradeStoreGateway(sessionState, idempotency))
    {
    }

    public PilotGradeStore(
        PilotSessionState sessionState,
        PilotIdempotentOperationRunner idempotency,
        IGradeStoreHttpClient client)
        : this(new PilotGradeStoreGateway(
            sessionState,
            idempotency,
            client ?? throw new ArgumentNullException(nameof(client))))
    {
    }

    private PilotGradeStore(PilotGradeStoreGateway gateway)
    {
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
    }

    public Task<GradePage> ListAsync(GradeFilter filter, CancellationToken ct = default) =>
        _gateway.ListAsync(filter, ct);

    public Task<IReadOnlyList<GradeRecord>> ListByStudentAsync(
        string studentCode,
        string schoolYear,
        string cycleCode,
        CancellationToken ct = default) =>
        _gateway.ListByStudentAsync(studentCode, schoolYear, cycleCode, ct);

    public Task<IReadOnlyList<GradeRecord>> ListByYearAsync(
        string schoolYear,
        string cycleCode,
        CancellationToken ct = default) =>
        _gateway.ListByYearAsync(schoolYear, cycleCode, ct);

    public Task<IReadOnlyList<GradeRecord>> ListZeroGradesAsync(
        GradeFilter filter,
        CancellationToken ct = default) =>
        _gateway.ListZeroGradesAsync(filter, ct);

    public Task<IReadOnlyList<GradeRecord>> ListUnresolvedTeacherAsync(
        string schoolYear,
        string cycleCode,
        CancellationToken ct = default) =>
        _gateway.ListUnresolvedTeacherAsync(schoolYear, cycleCode, ct);

    public Task<IReadOnlyList<GradeRecord>> ResolveTeacherAsync(
        ResolveGradeTeacherRequest request,
        CancellationToken ct = default) =>
        _gateway.ResolveTeacherAsync(request, ct);

    public Task SaveAsync(GradeRecord record, string? actor, CancellationToken ct = default) =>
        _gateway.SaveAsync(record, ct);

    public Task SaveManyAsync(
        IReadOnlyList<GradeRecord> records,
        string? actor,
        CancellationToken ct = default) =>
        _gateway.SaveManyAsync(records, ct);

    public Task<IReadOnlyList<GradeWriteResult>> SaveManyWithResultsAsync(
        IReadOnlyList<GradeRecord> records,
        string? actor,
        CancellationToken ct = default) =>
        _gateway.SaveManyWithResultsAsync(records, ct);

    public Task DeleteAsync(
        int id,
        string? actor,
        string? reason,
        CancellationToken ct = default) =>
        _gateway.DeleteAsync(id, reason, ct);

    public Task<GradeRecord?> FindByIdAsync(int id, CancellationToken ct = default) =>
        _gateway.FindByIdAsync(id, ct);

    public Task<ReassignGradeTeacherResult> ReassignTeacherAsync(
        ReassignGradeTeacherRequest request,
        CancellationToken ct = default) =>
        _gateway.ReassignTeacherAsync(request, ct);

    public Task<IReadOnlyList<GradeRecord>> PreviewReassignmentAsync(
        ReassignGradeTeacherRequest request,
        CancellationToken ct = default) =>
        _gateway.PreviewReassignmentAsync(request, ct);

    public Task<bool> IsTeacherEligibleForCycleAsync(
        int teacherId,
        string schoolYear,
        string cycleCode,
        CancellationToken ct = default) =>
        _gateway.IsTeacherEligibleForCycleAsync(teacherId, schoolYear, cycleCode, ct);

    public void Dispose() => _gateway.Dispose();
}

/// <summary>HTTPS-backed historical grade-value correction store.</summary>
public sealed class PilotGradeCorrectionStore : IGradeCorrectionStore, IDisposable
{
    private readonly PilotGradeStoreGateway _gateway;

    [ActivatorUtilitiesConstructor]
    public PilotGradeCorrectionStore(
        PilotSessionState sessionState,
        PilotIdempotentOperationRunner idempotency)
        : this(new PilotGradeStoreGateway(sessionState, idempotency))
    {
    }

    public PilotGradeCorrectionStore(
        PilotSessionState sessionState,
        PilotIdempotentOperationRunner idempotency,
        IGradeStoreHttpClient client)
        : this(new PilotGradeStoreGateway(
            sessionState,
            idempotency,
            client ?? throw new ArgumentNullException(nameof(client))))
    {
    }

    private PilotGradeCorrectionStore(PilotGradeStoreGateway gateway)
    {
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
    }

    public Task<GradeCorrectionSnapshot?> ReadSnapshotAsync(
        int gradeId,
        CancellationToken ct = default) =>
        _gateway.GetCorrectionSnapshotAsync(gradeId, ct);

    public Task CorrectAsync(
        GradeCorrectionRequest request,
        CancellationToken ct = default) =>
        _gateway.CorrectAsync(request, ConfirmedCorrection.Current, ct);

    public void Dispose() => _gateway.Dispose();
}

/// <summary>HTTPS-backed historical grade-teacher correction store.</summary>
public sealed class PilotGradeTeacherCorrectionStore : IGradeTeacherCorrectionStore, IDisposable
{
    private readonly PilotGradeStoreGateway _gateway;

    [ActivatorUtilitiesConstructor]
    public PilotGradeTeacherCorrectionStore(
        PilotSessionState sessionState,
        PilotIdempotentOperationRunner idempotency)
        : this(new PilotGradeStoreGateway(sessionState, idempotency))
    {
    }

    public PilotGradeTeacherCorrectionStore(
        PilotSessionState sessionState,
        PilotIdempotentOperationRunner idempotency,
        IGradeStoreHttpClient client)
        : this(new PilotGradeStoreGateway(
            sessionState,
            idempotency,
            client ?? throw new ArgumentNullException(nameof(client))))
    {
    }

    private PilotGradeTeacherCorrectionStore(PilotGradeStoreGateway gateway)
    {
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
    }

    public Task<GradeTeacherCorrectionSnapshot?> ReadSnapshotAsync(
        int gradeId,
        CancellationToken ct = default) =>
        _gateway.GetTeacherCorrectionSnapshotAsync(gradeId, ct);

    public Task<IReadOnlyList<EligibleTeacherOption>> ListEligibleTeachersAsync(
        string schoolYear,
        string cycleCode,
        CancellationToken ct = default) =>
        _gateway.ListEligibleTeachersAsync(schoolYear, cycleCode, ct);

    public Task CorrectAsync(
        GradeTeacherCorrectionRequest request,
        CancellationToken ct = default) =>
        _gateway.CorrectTeacherAsync(request, ConfirmedCorrection.Current, ct);

    public void Dispose() => _gateway.Dispose();
}

internal sealed class PilotGradeStoreGateway : IDisposable
{
    internal const string ResolveTeacherOperationKey = "grades.store.resolve-teacher";
    internal const string SaveOperationKey = "grades.store.save";
    internal const string SaveManyOperationKey = "grades.store.save-many";
    internal const string DeleteOperationKey = "grades.store.delete";
    internal const string ReassignTeacherOperationKey = "grades.store.reassign-teacher";
    internal const string CorrectOperationKey = "grades.store.correct";
    internal const string CorrectTeacherOperationKey = "grades.store.teacher-correct";

    private readonly PilotSessionState _sessionState;
    private readonly PilotIdempotentOperationRunner _idempotency;
    private readonly IGradeStoreHttpClient? _injectedClient;
    private readonly Lock _sync = new();
    private HttpClient? _httpClient;
    private IGradeStoreHttpClient? _client;
    private Uri? _baseUri;
    private bool _disposed;

    public PilotGradeStoreGateway(
        PilotSessionState sessionState,
        PilotIdempotentOperationRunner idempotency)
        : this(sessionState, idempotency, injectedClient: null)
    {
    }

    public PilotGradeStoreGateway(
        PilotSessionState sessionState,
        PilotIdempotentOperationRunner idempotency,
        IGradeStoreHttpClient? injectedClient)
    {
        _sessionState = sessionState ?? throw new ArgumentNullException(nameof(sessionState));
        _idempotency = idempotency ?? throw new ArgumentNullException(nameof(idempotency));
        _injectedClient = injectedClient;
    }

    public Task<GradePage> ListAsync(GradeFilter filter, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(filter);
        string schoolYear = RequireYear(filter.SchoolYear);
        string cycleCode = RequireCycle(filter.CycleCode);
        return ExecuteReadAsync(
            schoolYear,
            cycleCode,
            (client, scope, token) => client.ListAsync(filter, scope, token),
            ct);
    }

    public Task<IReadOnlyList<GradeRecord>> ListByStudentAsync(
        string studentCode,
        string schoolYear,
        string cycleCode,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(studentCode);
        return ExecuteReadAsync(
            RequireYear(schoolYear),
            RequireCycle(cycleCode),
            (client, scope, token) => client.ListByStudentAsync(studentCode, schoolYear, scope, token),
            ct);
    }

    public Task<IReadOnlyList<GradeRecord>> ListByYearAsync(
        string schoolYear,
        string cycleCode,
        CancellationToken ct) =>
        ExecuteReadAsync(
            RequireYear(schoolYear),
            RequireCycle(cycleCode),
            (client, scope, token) => client.ListByYearAsync(schoolYear, scope, token),
            ct);

    public Task<IReadOnlyList<GradeRecord>> ListZeroGradesAsync(
        GradeFilter filter,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(filter);
        return ExecuteReadAsync(
            RequireYear(filter.SchoolYear),
            RequireCycle(filter.CycleCode),
            (client, scope, token) => client.ListZeroGradesAsync(filter, scope, token),
            ct);
    }

    public Task<IReadOnlyList<GradeRecord>> ListUnresolvedTeacherAsync(
        string schoolYear,
        string cycleCode,
        CancellationToken ct) =>
        ExecuteReadAsync(
            RequireYear(schoolYear),
            RequireCycle(cycleCode),
            (client, scope, token) => client.ListUnresolvedTeacherAsync(schoolYear, scope, token),
            ct);

    public Task<IReadOnlyList<GradeRecord>> ResolveTeacherAsync(
        ResolveGradeTeacherRequest request,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        string year = RequireYear(request.SchoolYear);
        string cycle = RequireCycle(request.CycleCode);
        PilotSessionState.RequestScope sessionScope = PilotAcademicScope.Capture(_sessionState, year, cycle);
        GradeStoreCallScope callScope = BuildCallScope(sessionScope);
        return ExecuteIdempotentAsync(
            ResolveTeacherOperationKey,
            sessionScope,
            year,
            new { request, sessionScope.Token },
            (client, operationId, token) => client.ResolveTeacherAsync(
                request, operationId, callScope, token),
            ct);
    }

    public async Task SaveAsync(GradeRecord record, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(record);
        string year = RequireYear(record.SchoolYear);
        string cycle = RequireCycle(record.CycleCode);
        PilotSessionState.RequestScope sessionScope = PilotAcademicScope.Capture(_sessionState, year, cycle);
        GradeStoreCallScope callScope = BuildCallScope(sessionScope);
        try
        {
            await ExecuteIdempotentAsync(
                SaveOperationKey,
                sessionScope,
                year,
                new { record, sessionScope.Token },
                (client, operationId, token) => client.SaveAsync(record, operationId, callScope, token),
                ct).ConfigureAwait(false);
        }
        catch (Pencil2ApiException apiError) when (
            string.Equals(apiError.ErrorCode, "CONCURRENT_CHANGE", StringComparison.Ordinal))
        {
            // Match the local store contract (DB-03) so callers handle one
            // recoverable conflict type in both modes.
            throw new BusinessRuleException(apiError.Message, "CONCURRENT_CHANGE", apiError);
        }
    }

    public async Task SaveManyAsync(IReadOnlyList<GradeRecord> records, CancellationToken ct)
    {
        await SaveManyWithResultsAsync(records, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<GradeWriteResult>> SaveManyWithResultsAsync(
        IReadOnlyList<GradeRecord> records,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(records);
        if (records.Count == 0)
        {
            return Array.Empty<GradeWriteResult>();
        }

        GradeRecord first = records[0];
        string year = RequireYear(first.SchoolYear);
        string cycle = RequireCycle(first.CycleCode);
        foreach (GradeRecord record in records)
        {
            if (!string.Equals(record.SchoolYear, year, StringComparison.Ordinal)
                || !string.Equals(record.CycleCode, cycle, StringComparison.OrdinalIgnoreCase))
            {
                throw new BusinessRuleException(
                    "كل نقاط الدفعة يجب أن تنتمي إلى السنة والسلك الدراسيين نفسيهما.",
                    "PILOT_SCOPE_MISMATCH");
            }
        }

        PilotSessionState.RequestScope sessionScope = PilotAcademicScope.Capture(_sessionState, year, cycle);
        GradeStoreCallScope callScope = BuildCallScope(sessionScope);
        try
        {
            GradeStoreSaveManyResponse response = await ExecuteIdempotentAsync(
                SaveManyOperationKey,
                sessionScope,
                year,
                new { records, sessionScope.Token },
                (client, operationId, token) =>
                    client.SaveManyWithResultsAsync(records, operationId, callScope, token),
                ct).ConfigureAwait(false);
            return response.Results;
        }
        catch (Pencil2ApiException apiError) when (
            string.Equals(apiError.ErrorCode, "CONCURRENT_CHANGE", StringComparison.Ordinal))
        {
            // Match the local store contract (DB-03) so callers handle one
            // recoverable conflict type in both modes.
            throw new BusinessRuleException(apiError.Message, "CONCURRENT_CHANGE", apiError);
        }
    }

    public async Task DeleteAsync(int id, string? reason, CancellationToken ct)
    {
        PilotSessionState.RequestScope sessionScope = CaptureCurrentScope();
        string year = RequireYear(sessionScope.SchoolYear);
        GradeStoreCallScope callScope = BuildCallScope(sessionScope);
        await ExecuteIdempotentAsync(
            DeleteOperationKey,
            sessionScope,
            year,
            new { id, reason, sessionScope.Token },
            (client, operationId, token) =>
                client.DeleteAsync(id, year, reason, operationId, callScope, token),
            ct).ConfigureAwait(false);
    }

    public async Task<GradeRecord?> FindByIdAsync(int id, CancellationToken ct)
    {
        PilotSessionState.RequestScope sessionScope = CaptureCurrentScope();
        string year = RequireYear(sessionScope.SchoolYear);
        try
        {
            return await ExecuteReadAsync(
                year,
                RequireCycle(sessionScope.CycleCode),
                (client, scope, token) => client.FindByIdAsync(id, scope, token),
                ct).ConfigureAwait(false);
        }
        catch (Pencil2ApiException apiError) when (apiError.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public Task<IReadOnlyList<GradeRecord>> PreviewReassignmentAsync(
        ReassignGradeTeacherRequest request,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ExecuteReadAsync(
            RequireYear(request.SchoolYear),
            RequireCycle(request.CycleCode),
            (client, scope, token) => client.PreviewReassignmentAsync(request, scope, token),
            ct);
    }

    public Task<ReassignGradeTeacherResult> ReassignTeacherAsync(
        ReassignGradeTeacherRequest request,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        string year = RequireYear(request.SchoolYear);
        string cycle = RequireCycle(request.CycleCode);
        PilotSessionState.RequestScope sessionScope = PilotAcademicScope.Capture(_sessionState, year, cycle);
        GradeStoreCallScope callScope = BuildCallScope(sessionScope);
        return ExecuteIdempotentAsync(
            ReassignTeacherOperationKey,
            sessionScope,
            year,
            new { request, sessionScope.Token },
            (client, operationId, token) =>
                client.ReassignTeacherAsync(request, operationId, callScope, token),
            ct);
    }

    public Task<bool> IsTeacherEligibleForCycleAsync(
        int teacherId,
        string schoolYear,
        string cycleCode,
        CancellationToken ct) =>
        ExecuteReadAsync(
            RequireYear(schoolYear),
            RequireCycle(cycleCode),
            (client, scope, token) =>
                client.IsTeacherEligibleForCycleAsync(teacherId, schoolYear, scope, token),
            ct);

    public async Task<GradeCorrectionSnapshot?> GetCorrectionSnapshotAsync(
        int gradeId,
        CancellationToken ct)
    {
        if (gradeId <= 0)
        {
            return null;
        }

        PilotSessionState.RequestScope sessionScope = CaptureCurrentScope();
        string year = RequireYear(sessionScope.SchoolYear);
        try
        {
            return await ExecuteReadAsync(
                year,
                RequireCycle(sessionScope.CycleCode),
                (client, scope, token) =>
                    client.GetCorrectionSnapshotAsync(gradeId, year, scope, token),
                ct).ConfigureAwait(false);
        }
        catch (Pencil2ApiException apiError) when (
            apiError.StatusCode == HttpStatusCode.NotFound
            || string.Equals(apiError.ErrorCode, "GRADE_NOT_FOUND", StringComparison.Ordinal))
        {
            return null;
        }
    }

    public Task CorrectAsync(
        GradeCorrectionRequest request,
        ConfirmedCorrection? confirmedCorrection,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        GradeCorrection.Validate(request);
        ConfirmedCorrection confirmed = confirmedCorrection
            ?? throw new InvalidOperationException(
                "The historical grade correction must run inside a confirmed operation.");
        confirmed.RequireValid();

        string year = RequireYear(request.SchoolYear);
        string cycle = RequireCycle(request.CycleCode);
        PilotSessionState.RequestScope sessionScope = PilotAcademicScope.Capture(_sessionState, year, cycle);
        GradeStoreCallScope callScope = BuildCallScope(sessionScope);
        CorrectionOperation operation = GradeCorrection.For(request, cycle);
        if (!confirmed.Matches(operation))
        {
            throw new InvalidOperationException(
                "The historical grade correction does not match the confirmed operation.");
        }

        string reason = ResolveCorrectionReason(request.Reason, confirmed);
        CorrectionPrepareRequest preparation = BuildPreparation(operation, reason);
        GradeCorrectionRequest boundedRequest = request with { SchoolYear = year, CycleCode = cycle, Reason = reason };
        return ExecutePreparedIdempotentAsync(
            CorrectOperationKey,
            sessionScope,
            year,
            new { boundedRequest, sessionScope.Token },
            (client, token) => client.PrepareCorrectionAsync(preparation, callScope, token),
            (client, prepared, operationId, token) => client.CorrectAsync(
                new GradeCorrectionHttpRequest(
                    boundedRequest,
                    new ConfirmedCorrectionEnvelope(prepared.Token, reason)),
                operationId,
                callScope,
                token),
            ct);
    }

    public async Task<GradeTeacherCorrectionSnapshot?> GetTeacherCorrectionSnapshotAsync(
        int gradeId,
        CancellationToken ct)
    {
        if (gradeId <= 0)
        {
            return null;
        }

        PilotSessionState.RequestScope sessionScope = CaptureCurrentScope();
        string year = RequireYear(sessionScope.SchoolYear);
        try
        {
            return await ExecuteReadAsync(
                year,
                RequireCycle(sessionScope.CycleCode),
                (client, scope, token) =>
                    client.GetTeacherCorrectionSnapshotAsync(gradeId, year, scope, token),
                ct).ConfigureAwait(false);
        }
        catch (Pencil2ApiException apiError) when (
            apiError.StatusCode == HttpStatusCode.NotFound
            || string.Equals(apiError.ErrorCode, "GRADE_NOT_FOUND", StringComparison.Ordinal))
        {
            return null;
        }
    }

    public Task<IReadOnlyList<EligibleTeacherOption>> ListEligibleTeachersAsync(
        string schoolYear,
        string cycleCode,
        CancellationToken ct) =>
        ExecuteReadAsync(
            RequireYear(schoolYear),
            RequireCycle(cycleCode),
            (client, scope, token) => client.ListEligibleTeachersAsync(schoolYear, scope, token),
            ct);

    public Task CorrectTeacherAsync(
        GradeTeacherCorrectionRequest request,
        ConfirmedCorrection? confirmedCorrection,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        GradeTeacherCorrection.Validate(request);
        ConfirmedCorrection confirmed = confirmedCorrection
            ?? throw new InvalidOperationException(
                "The historical grade teacher correction must run inside a confirmed operation.");
        confirmed.RequireValid();

        string year = RequireYear(request.SchoolYear);
        string cycle = RequireCycle(request.CycleCode);
        PilotSessionState.RequestScope sessionScope = PilotAcademicScope.Capture(_sessionState, year, cycle);
        GradeStoreCallScope callScope = BuildCallScope(sessionScope);
        CorrectionOperation operation = GradeTeacherCorrection.For(request, cycle);
        if (!confirmed.Matches(operation))
        {
            throw new InvalidOperationException(
                "The historical grade teacher correction does not match the confirmed operation.");
        }

        string reason = ResolveCorrectionReason(request.Reason, confirmed);
        CorrectionPrepareRequest preparation = BuildPreparation(operation, reason);
        GradeTeacherCorrectionRequest boundedRequest = request with
        {
            SchoolYear = year,
            CycleCode = cycle,
            Reason = reason,
        };
        return ExecutePreparedIdempotentAsync(
            CorrectTeacherOperationKey,
            sessionScope,
            year,
            new { boundedRequest, sessionScope.Token },
            (client, token) => client.PrepareCorrectionAsync(preparation, callScope, token),
            (client, prepared, operationId, token) => client.CorrectTeacherAsync(
                new GradeTeacherCorrectionHttpRequest(
                    boundedRequest,
                    new ConfirmedCorrectionEnvelope(prepared.Token, reason)),
                operationId,
                callScope,
                token),
            ct);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        HttpClient? ownedClient;
        lock (_sync)
        {
            ownedClient = _httpClient;
            _httpClient = null;
            _client = null;
            _baseUri = null;
        }

        ownedClient?.Dispose();
    }

    private async Task<TResult> ExecuteReadAsync<TResult>(
        string schoolYear,
        string cycleCode,
        Func<IGradeStoreHttpClient, GradeStoreCallScope, CancellationToken, Task<TResult>> action,
        CancellationToken ct)
    {
        PilotSessionState.RequestScope sessionScope = PilotAcademicScope.Capture(
            _sessionState, schoolYear, cycleCode);
        GradeStoreCallScope callScope = BuildCallScope(sessionScope);
        IGradeStoreHttpClient client = GetClient();
        try
        {
            return await _sessionState.ExecuteAsync(
                sessionScope,
                (_, token) => action(client, callScope, token),
                ct).ConfigureAwait(false);
        }
        finally
        {
            PublishConfigVersion(client, sessionScope);
        }
    }

    private async Task<TResult> ExecuteIdempotentAsync<TPayload, TResult>(
        string operationKey,
        PilotSessionState.RequestScope sessionScope,
        string schoolYear,
        TPayload payload,
        Func<IGradeStoreHttpClient, string, CancellationToken, Task<TResult>> action,
        CancellationToken ct)
    {
        IGradeStoreHttpClient client = GetClient();
        try
        {
            return await _idempotency.ExecuteAsync(
                operationKey,
                sessionScope.CycleCode ?? string.Empty,
                schoolYear,
                payload,
                (operationId, token) => _sessionState.ExecuteAsync(
                    sessionScope,
                    (_, innerCt) => action(client, operationId, innerCt),
                    token),
                ct).ConfigureAwait(false);
        }
        finally
        {
            PublishConfigVersion(client, sessionScope);
        }
    }

    private async Task<TResult> ExecutePreparedIdempotentAsync<TPayload, TResult>(
        string operationKey,
        PilotSessionState.RequestScope sessionScope,
        string schoolYear,
        TPayload payload,
        Func<IGradeStoreHttpClient, CancellationToken, Task<CorrectionPrepareResponse>> prepare,
        Func<IGradeStoreHttpClient, CorrectionPrepareResponse, string, CancellationToken, Task<TResult>> send,
        CancellationToken ct)
    {
        IGradeStoreHttpClient client = GetClient();
        try
        {
            return await _idempotency.ExecutePreparedAsync(
                operationKey,
                sessionScope.CycleCode ?? string.Empty,
                schoolYear,
                payload,
                token => _sessionState.ExecuteAsync(
                    sessionScope,
                    (_, innerCt) => prepare(client, innerCt),
                    token),
                (prepared, operationId, token) => _sessionState.ExecuteAsync(
                    sessionScope,
                    (_, innerCt) => send(client, prepared, operationId, innerCt),
                    token),
                ct).ConfigureAwait(false);
        }
        finally
        {
            PublishConfigVersion(client, sessionScope);
        }
    }

    private IGradeStoreHttpClient GetClient()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_injectedClient is not null)
        {
            return _injectedClient;
        }

        Uri baseUri = _sessionState.ServerBaseUri
            ?? throw new AuthorizationException(
                AuthorizationErrorCodes.AuthRequired,
                "عنوان خادم Pencil2 غير متوفر.");
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_client is not null
                && _baseUri is not null
                && Uri.Compare(
                    _baseUri,
                    baseUri,
                    UriComponents.SchemeAndServer | UriComponents.Path,
                    UriFormat.SafeUnescaped,
                    StringComparison.OrdinalIgnoreCase) == 0)
            {
                return _client;
            }

            _httpClient?.Dispose();
            _httpClient = new HttpClient(
                PilotTransport.CreateHandler(_sessionState.Options))
            {
                BaseAddress = baseUri,
                Timeout = TimeSpan.FromSeconds(Math.Clamp(
                    _sessionState.Options.RequestTimeoutSeconds,
                    5,
                    120)),
            };
            _baseUri = baseUri;
            _client = new GradeStoreHttpClient(_httpClient);
            return _client;
        }
    }

    private PilotSessionState.RequestScope CaptureCurrentScope()
    {
        PilotSessionState.RequestScope scope = _sessionState.CaptureScope();
        _ = RequireYear(scope.SchoolYear);
        _ = RequireCycle(scope.CycleCode);
        return scope;
    }

    private void PublishConfigVersion(IGradeStoreHttpClient client, PilotSessionState.RequestScope sessionScope)
    {
        if (client.HasObservedConfigVersion)
        {
            _sessionState.ObserveConfigVersion(sessionScope, client.LastObservedConfigVersion);
        }
    }

    private static GradeStoreCallScope BuildCallScope(PilotSessionState.RequestScope scope)
    {
        string appVersion = string.IsNullOrWhiteSpace(scope.Client.AppVersion)
            ? ServerPilotOptions.ResolveClientAppVersion()
            : scope.Client.AppVersion.Trim();
        return new GradeStoreCallScope(
            scope.Token,
            scope.CycleCode,
            scope.SchoolYear,
            appVersion)
        {
            SchoolCode = scope.SchoolCode,
        };
    }

    private static CorrectionPrepareRequest BuildPreparation(
        CorrectionOperation operation,
        string reason) =>
        new(
            operation.Name,
            operation.SchoolYear,
            operation.CycleCode,
            nameof(Capability.GradesWrite),
            operation.Target.EntityType,
            operation.Target.EntityId,
            operation.Target.RelatedSection,
            operation.Target.InputDigest,
            operation.Target.SectionSpecified,
            reason);

    private static string ResolveCorrectionReason(string requestReason, ConfirmedCorrection confirmed)
    {
        confirmed.RequireValid();
        string confirmedReason = confirmed.Reason.Trim();
        if (string.IsNullOrWhiteSpace(confirmedReason))
        {
            throw new InvalidOperationException("A non-empty correction reason is required.");
        }

        if (!string.IsNullOrWhiteSpace(requestReason)
            && !string.Equals(requestReason.Trim(), confirmedReason, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The grade correction reason does not match the confirmation.");
        }

        return confirmedReason;
    }

    private static string RequireYear(string? schoolYear)
    {
        if (string.IsNullOrWhiteSpace(schoolYear))
        {
            throw new BusinessRuleException(
                AcademicWriteGuard.DefaultYearRequiredReason,
                "SCHOOL_YEAR_REQUIRED");
        }

        return schoolYear.Trim();
    }

    private static string RequireCycle(string? cycleCode)
    {
        if (string.IsNullOrWhiteSpace(cycleCode))
        {
            throw new BusinessRuleException(
                AcademicWriteGuard.DefaultCycleRequiredReason,
                AuthorizationErrorCodes.CycleRequired);
        }

        return cycleCode.Trim();
    }
}
