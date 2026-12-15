using System.Net.Http;
using Pencil2.Application.Auth;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.Fet;
using Pencil2.Application.Timetable;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Common;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;

namespace Pencil2.App.Services.Pilot;

public sealed class PilotTimetableDataStore : ITimetableDataStore, IDisposable
{
    public const string UpsertOperationKey = "timetable.store.upsert";
    public const string DeleteOperationKey = "timetable.store.delete";

    private readonly PilotExtrasTransport _transport;
    private readonly PilotSessionState _sessionState;
    private readonly PilotIdempotentOperationRunner _operations;

    public PilotTimetableDataStore(
        PilotSessionState sessionState,
        PilotIdempotentOperationRunner operations,
        Func<Uri, ITimetableAndImportExtrasHttpClient>? clientFactory = null)
    {
        _sessionState = sessionState;
        _transport = new PilotExtrasTransport(sessionState, clientFactory);
        _operations = operations ?? throw new ArgumentNullException(nameof(operations));
    }

    internal bool SupportsWorkspace =>
        _sessionState.Bootstrap is { SupportsTimetableWorkspace: true } bootstrap
        && bootstrap.AllowedPages.Contains("timetable-teachers", StringComparer.OrdinalIgnoreCase)
        && bootstrap.AllowedPages.Contains("timetable-students", StringComparer.OrdinalIgnoreCase)
        && bootstrap.AllowedPages.Contains("timetable-rooms", StringComparer.OrdinalIgnoreCase);

    public async Task<TimetableDataRow?> GetAsync(
        string schoolYear,
        string cycleCode,
        CancellationToken ct = default)
    {
        PilotExtrasScope scope = _transport.CaptureScope(schoolYear, cycleCode);
        TimetableDataDocumentDto? response = await _transport.ExecuteAsync(
            scope,
            (client, callScope, token) => client.GetDocumentAsync(
                scope.SchoolYear, callScope, token),
            ct).ConfigureAwait(false);
        return response is null ? null : ToRow(response);
    }

    public async Task<IReadOnlyList<TimetableDataRow>> ListByYearAsync(
        string schoolYear,
        CancellationToken ct = default)
    {
        PilotExtrasScope scope = _transport.CaptureScope(schoolYear);
        return await ListByScopeAsync(scope, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<TimetableDataRow>> ListByYearAndCycleAsync(
        string schoolYear,
        string cycleCode,
        CancellationToken ct = default)
    {
        PilotExtrasScope scope = _transport.CaptureScope(schoolYear, cycleCode);
        return await ListByScopeAsync(scope, ct).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<TimetableDataRow>> ListByScopeAsync(
        PilotExtrasScope scope,
        CancellationToken ct)
    {
        IReadOnlyList<TimetableDataDocumentDto> response = await _transport.ExecuteAsync(
            scope,
            (client, callScope, token) => client.ListDocumentsAsync(
                scope.SchoolYear, callScope, token),
            ct).ConfigureAwait(false);
        return response.Select(ToRow).ToArray();
    }

    public Task UpsertAsync(
        string schoolYear,
        string cycleCode,
        string json,
        CancellationToken ct = default) =>
        UpsertAsync(
            schoolYear,
            cycleCode,
            json,
            expectedRevision: null,
            expectedGenerationId: null,
            policyJson: null,
            newGenerationId: null,
            ct: ct);

    public async Task UpsertAsync(
        string schoolYear,
        string cycleCode,
        string json,
        int? expectedRevision,
        string? expectedGenerationId = null,
        string? policyJson = null,
        string? newGenerationId = null,
        CancellationToken ct = default)
    {
        PilotExtrasScope scope = _transport.CaptureScope(schoolYear, cycleCode);
        var request = new TimetableDataUpsertRequest(
            scope.SchoolYear,
            scope.CycleCode,
            json,
            expectedRevision,
            expectedGenerationId,
            policyJson,
            newGenerationId);

        await _operations.ExecuteAsync(
            UpsertOperationKey,
            scope.CycleCode,
            scope.SchoolYear,
            request,
            (operationId, token) => _transport.ExecuteAsync(
                scope,
                (client, callScope, innerToken) =>
                    client.UpsertDocumentAsync(request, operationId, callScope, innerToken),
                token),
            ct).ConfigureAwait(false);
    }

    public async Task DeleteAsync(
        string schoolYear,
        string cycleCode,
        CancellationToken ct = default)
    {
        PilotExtrasScope scope = _transport.CaptureScope(schoolYear, cycleCode);
        await _operations.ExecuteAsync(
            DeleteOperationKey,
            scope.CycleCode,
            scope.SchoolYear,
            new { scope.SchoolYear, scope.CycleCode },
            (operationId, token) => _transport.ExecuteAsync(
                scope,
                (client, callScope, innerToken) =>
                    client.DeleteDocumentAsync(scope.SchoolYear, operationId, callScope, innerToken),
                token),
            ct).ConfigureAwait(false);
    }

    public void Dispose() => _transport.Dispose();

    private static TimetableDataRow ToRow(TimetableDataDocumentDto dto) =>
        new()
        {
            SchoolYear = dto.SchoolYear,
            CycleCode = dto.CycleCode,
            DataJson = dto.DataJson,
            UpdatedAt = dto.UpdatedAt,
            Revision = dto.Revision,
            GenerationId = dto.GenerationId,
            PolicyJson = dto.PolicyJson,
        };
}

public sealed class PilotTimetableAuditSink : ITimetableAuditSink, IDisposable
{
    public const string OperationKey = "timetable.store.audit";

    private readonly PilotExtrasTransport _transport;
    private readonly PilotIdempotentOperationRunner _operations;

    public PilotTimetableAuditSink(
        PilotSessionState sessionState,
        PilotIdempotentOperationRunner operations,
        Func<Uri, ITimetableAndImportExtrasHttpClient>? clientFactory = null)
    {
        _transport = new PilotExtrasTransport(sessionState, clientFactory);
        _operations = operations ?? throw new ArgumentNullException(nameof(operations));
    }

    public async Task RecordAsync(
        ActorContext actor,
        string schoolYear,
        string cycleCode,
        int? previousRevision,
        int newRevision,
        string generationId,
        string? changedLessonsSummary,
        TimetableDocument document,
        bool isNew,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(document);
        PilotExtrasScope scope = _transport.CaptureScope(schoolYear, cycleCode);
        var request = new TimetableAuditRequest(
            scope.SchoolYear,
            scope.CycleCode,
            previousRevision,
            newRevision,
            generationId,
            changedLessonsSummary,
            TimetableDocumentCodec.Encode(document),
            isNew);

        await _operations.ExecuteAsync(
            OperationKey,
            scope.CycleCode,
            scope.SchoolYear,
            request,
            (operationId, token) => _transport.ExecuteAsync(
                scope,
                (client, callScope, innerToken) =>
                    client.RecordAuditAsync(request, operationId, callScope, innerToken),
                token),
            ct).ConfigureAwait(false);
    }

    public void Dispose() => _transport.Dispose();
}

public sealed class PilotSubjectAliasStore : ISubjectAliasStore, IDisposable
{
    public const string UpsertOperationKey = "imports.fet-mappings.subject-alias.upsert";

    private readonly PilotExtrasTransport _transport;
    private readonly PilotIdempotentOperationRunner _operations;

    public PilotSubjectAliasStore(
        PilotSessionState sessionState,
        PilotIdempotentOperationRunner operations,
        Func<Uri, ITimetableAndImportExtrasHttpClient>? clientFactory = null)
    {
        _transport = new PilotExtrasTransport(sessionState, clientFactory);
        _operations = operations ?? throw new ArgumentNullException(nameof(operations));
    }

    public async Task<IReadOnlyList<SubjectAlias>> ListByCycleAsync(
        string cycleCode,
        CancellationToken ct = default)
    {
        PilotExtrasScope scope = _transport.CaptureScope(cycleCode: cycleCode);
        IReadOnlyList<SubjectAliasDto> response = await _transport.ExecuteAsync(
            scope,
            static (client, callScope, token) => client.ListSubjectAliasesAsync(callScope, token),
            ct).ConfigureAwait(false);
        return response.Select(ToEntity).ToArray();
    }

    public async Task UpsertAsync(
        string cycleCode,
        string rawAlias,
        string subjectCode,
        string source = "manual:fet",
        CancellationToken ct = default)
    {
        PilotExtrasScope scope = _transport.CaptureScope(cycleCode: cycleCode);
        var request = new SubjectAliasUpsertRequest(
            rawAlias,
            subjectCode,
            scope.CycleCode,
            source);
        await _operations.ExecuteAsync(
            UpsertOperationKey,
            scope.CycleCode,
            scope.SchoolYear,
            request,
            (operationId, token) => _transport.ExecuteAsync(
                scope,
                (client, callScope, innerToken) =>
                    client.UpsertSubjectAliasAsync(request, operationId, callScope, innerToken),
                token),
            ct).ConfigureAwait(false);
    }

    public void Dispose() => _transport.Dispose();

    private static SubjectAlias ToEntity(SubjectAliasDto dto) =>
        new()
        {
            CycleCode = dto.CycleCode,
            RawAlias = dto.RawAlias,
            NormalizedAlias = dto.NormalizedAlias,
            SubjectCode = dto.SubjectCode,
            Source = dto.Source,
            NormalizerVersion = dto.NormalizerVersion,
        };
}

public sealed class PilotSectionStore : ISectionStore, IDisposable
{
    private readonly PilotExtrasTransport _transport;

    public PilotSectionStore(
        PilotSessionState sessionState,
        Func<Uri, ITimetableAndImportExtrasHttpClient>? clientFactory = null)
    {
        _transport = new PilotExtrasTransport(sessionState, clientFactory);
    }

    public async Task<IReadOnlyList<Section>> ListActiveByYearAndCycleAsync(
        string schoolYear,
        string cycleCode,
        CancellationToken ct = default)
    {
        PilotExtrasScope scope = _transport.CaptureScope(schoolYear, cycleCode);
        IReadOnlyList<SectionDto> response = await _transport.ExecuteAsync(
            scope,
            (client, callScope, token) =>
                client.ListSectionsAsync(scope.SchoolYear, callScope, token),
            ct).ConfigureAwait(false);
        return response.Select(ToEntity).ToArray();
    }

    public async Task<IReadOnlyList<SectionAlias>> ListAliasesByCycleAsync(
        string cycleCode,
        CancellationToken ct = default)
    {
        PilotExtrasScope scope = _transport.CaptureScope(cycleCode: cycleCode);
        IReadOnlyList<SectionAliasDto> response = await _transport.ExecuteAsync(
            scope,
            static (client, callScope, token) => client.ListSectionAliasesAsync(callScope, token),
            ct).ConfigureAwait(false);
        return response.Select(ToEntity).ToArray();
    }

    public void Dispose() => _transport.Dispose();

    private static Section ToEntity(SectionDto dto) =>
        new()
        {
            SectionCode = dto.SectionCode,
            RawName = dto.RawName,
            NormalizedName = dto.NormalizedName,
            CycleCode = dto.CycleCode,
            LevelCode = dto.LevelCode,
            StreamCode = dto.StreamCode,
            SchoolYear = dto.SchoolYear,
            IsActive = dto.IsActive,
            NormalizerVersion = dto.NormalizerVersion,
        };

    private static SectionAlias ToEntity(SectionAliasDto dto) =>
        new()
        {
            CycleCode = dto.CycleCode,
            RawAlias = dto.RawAlias,
            NormalizedAlias = dto.NormalizedAlias,
            SectionCode = dto.SectionCode,
            Source = dto.Source,
            NormalizerVersion = dto.NormalizerVersion,
        };
}

public sealed class PilotFetSectionMappingStore : IFetSectionMappingStore, IDisposable
{
    public const string UpsertOperationKey = "imports.fet-mappings.section-mapping.upsert";

    private readonly PilotExtrasTransport _transport;
    private readonly PilotIdempotentOperationRunner _operations;

    public PilotFetSectionMappingStore(
        PilotSessionState sessionState,
        PilotIdempotentOperationRunner operations,
        Func<Uri, ITimetableAndImportExtrasHttpClient>? clientFactory = null)
    {
        _transport = new PilotExtrasTransport(sessionState, clientFactory);
        _operations = operations ?? throw new ArgumentNullException(nameof(operations));
    }

    public async Task<IReadOnlyList<FetSectionMapping>> ListByYearAndCycleAsync(
        string schoolYear,
        string cycleCode,
        CancellationToken ct = default)
    {
        PilotExtrasScope scope = _transport.CaptureScope(schoolYear, cycleCode);
        IReadOnlyList<FetSectionMappingDto> response = await _transport.ExecuteAsync(
            scope,
            (client, callScope, token) =>
                client.ListSectionMappingsAsync(scope.SchoolYear, callScope, token),
            ct).ConfigureAwait(false);
        return response.Select(ToEntity).ToArray();
    }

    public async Task UpsertAsync(
        string schoolYear,
        string cycleCode,
        string sourceName,
        string sectionCode,
        CancellationToken ct = default)
    {
        PilotExtrasScope scope = _transport.CaptureScope(schoolYear, cycleCode);
        var request = new FetSectionMappingUpsertRequest(
            scope.SchoolYear,
            scope.CycleCode,
            sourceName,
            sectionCode);
        await _operations.ExecuteAsync(
            UpsertOperationKey,
            scope.CycleCode,
            scope.SchoolYear,
            request,
            (operationId, token) => _transport.ExecuteAsync(
                scope,
                (client, callScope, innerToken) =>
                    client.UpsertSectionMappingAsync(request, operationId, callScope, innerToken),
                token),
            ct).ConfigureAwait(false);
    }

    public void Dispose() => _transport.Dispose();

    private static FetSectionMapping ToEntity(FetSectionMappingDto dto) =>
        new()
        {
            SchoolYear = dto.SchoolYear,
            CycleCode = dto.CycleCode,
            SourceName = dto.SourceName,
            SectionCode = dto.SectionCode,
        };
}

internal sealed class PilotExtrasTransport : IDisposable
{
    private readonly PilotSessionState _sessionState;
    private readonly Func<Uri, ITimetableAndImportExtrasHttpClient> _clientFactory;
    private readonly Lock _gate = new();
    private Uri? _clientUri;
    private ITimetableAndImportExtrasHttpClient? _client;
    private bool _disposed;

    public PilotExtrasTransport(
        PilotSessionState sessionState,
        Func<Uri, ITimetableAndImportExtrasHttpClient>? clientFactory)
    {
        _sessionState = sessionState ?? throw new ArgumentNullException(nameof(sessionState));
        _clientFactory = clientFactory ?? (baseUri => CreateDefaultClient(baseUri, _sessionState.Options));
    }

    public PilotExtrasScope CaptureScope(
        string? schoolYear = null,
        string? cycleCode = null)
    {
        if (!_sessionState.IsPilotMode)
        {
            throw new BusinessRuleException("وضع الخادم المركزي غير مفعّل.", "PILOT_DISABLED");
        }

        PilotSessionState.RequestScope active = _sessionState.CaptureScope();
        string expectedYear = (active.SchoolYear ?? string.Empty).Trim();
        string expectedCycle = (active.CycleCode ?? string.Empty).Trim();
        string year = string.IsNullOrWhiteSpace(schoolYear) ? expectedYear : schoolYear.Trim();
        string cycle = string.IsNullOrWhiteSpace(cycleCode) ? expectedCycle : cycleCode.Trim();

        if (string.IsNullOrWhiteSpace(year))
        {
            throw new BusinessRuleException(
                AcademicWriteGuard.DefaultYearRequiredReason,
                "SCHOOL_YEAR_REQUIRED");
        }

        if (string.IsNullOrWhiteSpace(cycle))
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.CycleRequired,
                AcademicWriteGuard.DefaultCycleRequiredReason);
        }

        if (!string.Equals(expectedYear, year, StringComparison.Ordinal)
            || !string.Equals(expectedCycle, cycle, StringComparison.Ordinal))
        {
            throw new BusinessRuleException(
                "السنة الدراسية أو السلك لا يطابقان جلسة الخادم الحالية.",
                AcademicWriteGuardErrorCodes.NonCurrentYear);
        }

        var callScope = new TimetableAndImportExtrasCallScope(
            active.Token,
            cycle,
            year,
            string.IsNullOrWhiteSpace(active.Client.AppVersion) ? Pencil2.App.Services.ServerPilotOptions.ResolveClientAppVersion() : active.Client.AppVersion)
        {
            SchoolCode = active.SchoolCode,
        };
        return new PilotExtrasScope(active, callScope, year, cycle);
    }

    public Task<TResponse> ExecuteAsync<TResponse>(
        PilotExtrasScope scope,
        Func<ITimetableAndImportExtrasHttpClient, TimetableAndImportExtrasCallScope, CancellationToken, Task<TResponse>> operation,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(operation);
        ITimetableAndImportExtrasHttpClient client = GetClient();
        return _sessionState.ExecuteAsync(
            scope.RequestScope,
            (_, token) => operation(client, scope.CallScope, token),
            ct);
    }

    public Task<bool> ExecuteAsync(
        PilotExtrasScope scope,
        Func<ITimetableAndImportExtrasHttpClient, TimetableAndImportExtrasCallScope, CancellationToken, Task> operation,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(operation);
        ITimetableAndImportExtrasHttpClient client = GetClient();
        return _sessionState.ExecuteAsync(
            scope.RequestScope,
            async (_, token) =>
            {
                await operation(client, scope.CallScope, token).ConfigureAwait(false);
                return true;
            },
            ct);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            (_client as IDisposable)?.Dispose();
            _client = null;
            _clientUri = null;
        }
    }

    private ITimetableAndImportExtrasHttpClient GetClient()
    {
        Uri baseUri = _sessionState.ServerBaseUri
            ?? throw new BusinessRuleException("عنوان خادم الجلسة غير معروف.", "PILOT_SERVER_URI_REQUIRED");
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_client is not null && Equals(_clientUri, baseUri))
            {
                return _client;
            }

            (_client as IDisposable)?.Dispose();
            _client = _clientFactory(baseUri);
            _clientUri = baseUri;
            return _client;
        }
    }

    private static TimetableAndImportExtrasHttpClient CreateDefaultClient(Uri baseUri, ServerPilotOptions options)
    {
        HttpClient httpClient = PilotTransport.CreateHttpClient(options, baseUri);
        return new TimetableAndImportExtrasHttpClient(httpClient);
    }
}

internal sealed record PilotExtrasScope(
    PilotSessionState.RequestScope RequestScope,
    TimetableAndImportExtrasCallScope CallScope,
    string SchoolYear,
    string CycleCode);
