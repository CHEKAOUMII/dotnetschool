using System.Net;
using System.Net.Http;
using Pencil2.Application.Auth;
using Pencil2.Application.Timetable;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Common;

namespace Pencil2.App.Services.Pilot;

/// <summary>
/// Hydrated server-backed workspace snapshot for Timetable Redistribution in Pilot mode.
/// </summary>
public sealed record PilotRedistributionWorkspaceSnapshot(
    string CycleCode,
    string SchoolYear,
    bool HasTimetable,
    TimetableDocument Document,
    TimetableValidationPolicy Policy,
    int Revision,
    string? GenerationId,
    OtherCycleOccupancy OtherCycles,
    IReadOnlyList<RedistributionCandidateTeacher> CandidateTeachers,
    bool IsReadOnly,
    string? ReadOnlyReason,
    bool CanSyncGrades);

/// <summary>
/// Pilot gateway for <c>timetable-redistribution</c>: loads the redistribution workspace,
/// evaluates grade-reassignment impact, and performs idempotent optimistic-concurrency saves
/// over HTTPS without ever opening local SQLite.
/// </summary>
public interface IPilotTimetableRedistributionGateway
{
    bool IsRemote { get; }

    Task<PilotRedistributionWorkspaceSnapshot> LoadWorkspaceAsync(
        string schoolYear,
        string cycleCode,
        CancellationToken ct = default);

    Task<IReadOnlyList<GradeSyncReviewItem>> EvaluateGradeImpactAsync(
        string schoolYear,
        string cycleCode,
        IReadOnlyList<GradeImpactCandidateDto> candidates,
        CancellationToken ct = default);

    Task<TimetableSaveResult> SaveAsync(
        TimetableSaveRequest request,
        CancellationToken ct = default);
}

/// <summary>
/// Session-scoped HTTPS implementation of <see cref="IPilotTimetableRedistributionGateway"/>.
/// Parent registration hook inside <c>AppComposition.AddPencil2PilotOverrides</c>:
/// <code>
/// services.AddSingleton&lt;IPilotTimetableRedistributionGateway, PilotTimetableRedistributionGateway&gt;();
/// </code>
/// </summary>
public sealed class PilotTimetableRedistributionGateway : IPilotTimetableRedistributionGateway, IDisposable
{
    public const string SaveOperationKey = "timetable.redistribution.save";

    private readonly PilotSessionState _sessionState;
    private readonly PilotIdempotentOperationRunner _idempotency;
    private readonly Func<Uri, ITimetableRedistributionClient> _clientFactory;
    private readonly List<HttpClient> _ownedHttpClients = [];
    private readonly Dictionary<string, ITimetableRedistributionClient> _clients = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _gate = new();
    private bool _disposed;

    public PilotTimetableRedistributionGateway(
        PilotSessionState sessionState,
        PilotIdempotentOperationRunner idempotency,
        Func<Uri, ITimetableRedistributionClient>? clientFactory = null)
    {
        _sessionState = sessionState ?? throw new ArgumentNullException(nameof(sessionState));
        _idempotency = idempotency ?? throw new ArgumentNullException(nameof(idempotency));
        _clientFactory = clientFactory ?? CreateDefaultClient;
    }

    public bool IsRemote => _sessionState.IsPilotMode;

    public async Task<PilotRedistributionWorkspaceSnapshot> LoadWorkspaceAsync(
        string schoolYear,
        string cycleCode,
        CancellationToken ct = default)
    {
        (PilotSessionState.RequestScope activeScope, TimetableRedistributionCallScope callScope, string trimmedYear, string trimmedCycle) =
            CaptureVerifiedScope(schoolYear, cycleCode);

        ITimetableRedistributionClient client = GetOrCreateClient();
        TimetableRedistributionWorkspaceResponse response;
        try
        {
            response = await _sessionState.ExecuteAsync(
                activeScope,
                (_, token) => client.GetWorkspaceAsync(trimmedYear, callScope, token),
                ct).ConfigureAwait(false);
        }
        catch (Pencil2ApiException api) when (api.StatusCode == HttpStatusCode.Unauthorized)
        {
            _sessionState.NotifyUnauthorized(callScope.SessionToken);
            throw;
        }

        PublishConfigVersion(client, activeScope);
        EnsureResponseScope(response.CycleCode, response.SchoolYear, trimmedCycle, trimmedYear);

        TimetableDocument doc;
        if (!string.IsNullOrWhiteSpace(response.DataJson)
            && TimetableDocumentCodec.TryDecode(response.DataJson, out TimetableDocument? decoded, out _)
            && decoded is not null)
        {
            doc = decoded;
        }
        else
        {
            doc = new TimetableDocument { Version = TimetableDocument.CurrentVersion };
        }

        TimetableValidationPolicy policy = TimetableValidationPolicy.FromJson(response.PolicyJson);
        OtherCycleOccupancy otherCycles = FromDto(response.OtherCycleOccupancy);
        IReadOnlyList<RedistributionCandidateTeacher> candidates = response.CandidateTeachers
            .Select(c => new RedistributionCandidateTeacher(
                c.TeacherId,
                c.TeacherKey,
                c.DisplayName,
                c.SpecialtySubject,
                c.IsAlternativeSpecialty,
                c.Warning))
            .ToArray();

        return new PilotRedistributionWorkspaceSnapshot(
            CycleCode: response.CycleCode,
            SchoolYear: response.SchoolYear,
            HasTimetable: response.HasTimetable,
            Document: doc,
            Policy: policy,
            Revision: response.Revision,
            GenerationId: response.GenerationId,
            OtherCycles: otherCycles,
            CandidateTeachers: candidates,
            IsReadOnly: response.IsReadOnly,
            ReadOnlyReason: response.ReadOnlyReason,
            CanSyncGrades: response.CanSyncGrades);
    }

    public async Task<IReadOnlyList<GradeSyncReviewItem>> EvaluateGradeImpactAsync(
        string schoolYear,
        string cycleCode,
        IReadOnlyList<GradeImpactCandidateDto> candidates,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(candidates);

        (PilotSessionState.RequestScope activeScope, TimetableRedistributionCallScope callScope, string trimmedYear, string trimmedCycle) =
            CaptureVerifiedScope(schoolYear, cycleCode);

        ITimetableRedistributionClient client = GetOrCreateClient();
        TimetableGradeImpactResponse response;
        try
        {
            var request = new TimetableGradeImpactRequest(trimmedYear, trimmedCycle, candidates);
            response = await _sessionState.ExecuteAsync(
                activeScope,
                (_, token) => client.EvaluateGradeImpactAsync(request, callScope, token),
                ct).ConfigureAwait(false);
        }
        catch (Pencil2ApiException api) when (api.StatusCode == HttpStatusCode.Unauthorized)
        {
            _sessionState.NotifyUnauthorized(callScope.SessionToken);
            throw;
        }

        PublishConfigVersion(client, activeScope);
        EnsureResponseScope(response.CycleCode, response.SchoolYear, trimmedCycle, trimmedYear);

        return response.Items
            .Select(item => new GradeSyncReviewItem(
                item.ClassName,
                item.SubjectCode,
                item.SubjectName,
                item.OldTeacherKey,
                item.OldTeacherId,
                item.OldTeacherName,
                item.NewTeacherKey,
                item.NewTeacherId,
                item.NewTeacherName,
                item.SelectedSemesters,
                item.MatchedRecordsCount,
                item.PreviewedGradeIds,
                item.CanSync,
                item.IsSubgroupAmbiguous,
                item.IsPermissionDenied,
                item.Reason,
                item.AttributableStudentCodes))
            .ToArray();
    }

    public async Task<TimetableSaveResult> SaveAsync(
        TimetableSaveRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        (PilotSessionState.RequestScope activeScope, TimetableRedistributionCallScope callScope, string trimmedYear, string trimmedCycle) =
            CaptureVerifiedScope(request.SchoolYear, request.CycleCode);

        string dataJson = TimetableDocumentCodec.Encode(request.Document);
        string? policyJson = request.UpdateSchoolPolicy
            ? (request.PolicyJson ?? request.Policy?.ToJson())
            : request.Policy?.ToJson();

        TimetableGradeSyncIntentDto[]? intentDtos = request.GradeSyncIntents is { Count: > 0 }
            ? request.GradeSyncIntents.Select(ToDto).ToArray()
            : null;

        OtherCycleOccupancyDto? baselineOtherCyclesDto = request.BaselineOtherCycles is not null
            ? ToDto(request.BaselineOtherCycles)
            : null;

        TimetableRedistributionSaveRequest saveRequest = new(
            SchoolYear: trimmedYear,
            CycleCode: trimmedCycle,
            DataJson: dataJson,
            ExpectedRevision: request.ExpectedRevision,
            ExpectedGenerationId: request.ExpectedGenerationId,
            PolicyJson: policyJson,
            UpdateSchoolPolicy: request.UpdateSchoolPolicy,
            IsRedistribution: true,
            ChangeSummary: request.ChangeSummary,
            GradeSyncIntents: intentDtos,
            BaselineOtherCycles: baselineOtherCyclesDto);

        ITimetableRedistributionClient client = GetOrCreateClient();

        try
        {
            TimetableRedistributionSaveResponse response = await _idempotency.ExecuteAsync(
                SaveOperationKey,
                trimmedCycle,
                trimmedYear,
                new { saveRequest, callScope.SessionToken },
                (operationId, token) => _sessionState.ExecuteAsync(
                    activeScope,
                    (_, innerCt) => client.SaveAsync(saveRequest, operationId, callScope, innerCt),
                    token),
                ct).ConfigureAwait(false);

            PublishConfigVersion(client, activeScope);
            return TimetableSaveResult.Saved(response.NewRevision, response.NewGenerationId);
        }
        catch (Pencil2ApiException api) when (api.StatusCode == HttpStatusCode.Unauthorized)
        {
            _sessionState.NotifyUnauthorized(callScope.SessionToken);
            throw;
        }
        catch (Pencil2ApiException api) when (IsMappedClientSaveFailure(api))
        {
            return MapSaveApiFailure(api);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        List<HttpClient> httpClients;
        List<ITimetableRedistributionClient> redistributionClients;
        lock (_gate)
        {
            httpClients = [.. _ownedHttpClients];
            _ownedHttpClients.Clear();
            redistributionClients = [.. _clients.Values];
            _clients.Clear();
        }

        foreach (ITimetableRedistributionClient client in redistributionClients)
        {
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

    private (
        PilotSessionState.RequestScope ActiveScope,
        TimetableRedistributionCallScope CallScope,
        string TrimmedYear,
        string TrimmedCycle) CaptureVerifiedScope(string schoolYear, string cycleCode)
    {
        if (!IsRemote)
        {
            throw new BusinessRuleException("وضع الخادم المركزي غير مفعّل.", "PILOT_DISABLED");
        }

        if (string.IsNullOrWhiteSpace(schoolYear))
        {
            throw new BusinessRuleException(AcademicWriteGuard.DefaultYearRequiredReason, "SCHOOL_YEAR_REQUIRED");
        }

        if (string.IsNullOrWhiteSpace(cycleCode))
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.CycleRequired,
                AcademicWriteGuard.DefaultCycleRequiredReason);
        }

        string trimmedYear = schoolYear.Trim();
        string trimmedCycle = cycleCode.Trim();

        PilotSessionState.RequestScope activeScope = _sessionState.CaptureScope();
        if (!string.Equals(activeScope.CycleCode?.Trim(), trimmedCycle, StringComparison.Ordinal))
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.CycleRequired,
                AcademicWriteGuard.DefaultCycleRequiredReason);
        }

        if (!string.Equals(activeScope.SchoolYear?.Trim(), trimmedYear, StringComparison.Ordinal))
        {
            throw new BusinessRuleException(
                "السنة الدراسية المطلوبة لا تطابق سنة الجلسة.",
                AcademicWriteGuardErrorCodes.NonCurrentYear);
        }

        SettingsBootstrapResponse? bootstrap = _sessionState.Bootstrap;
        if (bootstrap is not null && !IsPageAllowed(bootstrap, "timetable-redistribution"))
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.Forbidden,
                AcademicWriteGuard.DefaultForbiddenReason);
        }

        string appVersion = string.IsNullOrWhiteSpace(activeScope.Client.AppVersion)
            ? ServerPilotOptions.ResolveClientAppVersion()
            : activeScope.Client.AppVersion.Trim();

        TimetableRedistributionCallScope callScope = new(
            activeScope.Token,
            trimmedCycle,
            trimmedYear,
            appVersion)
        {
            SchoolCode = activeScope.SchoolCode,
        };

        return (activeScope, callScope, trimmedYear, trimmedCycle);
    }

    private static bool IsPageAllowed(SettingsBootstrapResponse bootstrap, string pageKey)
    {
        string normalized = PageAccess.NormalizePageKey(pageKey);
        return bootstrap.AllowedPages.Any(page =>
            string.Equals(PageAccess.NormalizePageKey(page), normalized, StringComparison.OrdinalIgnoreCase));
    }

    private static void EnsureResponseScope(
        string responseCycle,
        string responseYear,
        string expectedCycle,
        string expectedYear)
    {
        if (!string.Equals(responseCycle?.Trim(), expectedCycle, StringComparison.Ordinal)
            || !string.Equals(responseYear?.Trim(), expectedYear, StringComparison.Ordinal))
        {
            throw new BusinessRuleException(
                "استجابة الخادم لا تطابق السلك التعليمي أو السنة الدراسية للجلسة.",
                "PILOT_SCOPE_MISMATCH");
        }
    }

    private static bool IsMappedClientSaveFailure(Pencil2ApiException api) =>
        api.StatusCode is HttpStatusCode.Forbidden
            or HttpStatusCode.Conflict
            or HttpStatusCode.UnprocessableEntity;

    private static TimetableSaveResult MapSaveApiFailure(Pencil2ApiException api)
    {
        if (api.StatusCode == HttpStatusCode.Forbidden)
        {
            return TimetableSaveResult.Unauthorized("ليست لديك صلاحية لحفظ جدول الحصص أو مزامنة النقط.");
        }

        if (api.StatusCode == HttpStatusCode.Conflict)
        {
            return api.ErrorCode.ToUpperInvariant() switch
            {
                "TIMETABLE_STALE_REVISION" => TimetableSaveResult.StaleRevision(
                    "تغيّرت نسخة جدول الحصص المحفوظة أثناء التعديل. أعد تحميل الجدول ثم حاول مجددًا."),
                "TIMETABLE_CONCURRENCY_CONFLICT" => TimetableSaveResult.ConcurrencyConflict(
                    "تم تعديل جدول الحصص أو النقط المرتبطة به في هذه الأثناء. أعد تحميل الصفحة ثم حاول مجددًا."),
                "YEAR_CLOSED" => TimetableSaveResult.ClosedYear(
                    "السنة الدراسية مغلقة ولا تقبل التعديل."),
                "TERM_CLOSED" => TimetableSaveResult.ClosedYear(
                    "الفترة الدراسية مغلقة أمام تعديل النقط."),
                "NON_CURRENT_SCHOOL_YEAR" => TimetableSaveResult.ClosedYear(
                    "لا يسمح بتعديل سنة غير السنة الدراسية الحالية دون تصحيح مصرح به."),
                _ => TimetableSaveResult.ConcurrencyConflict(
                    "تعذر إتمام حفظ جدول الحصص بسبب تعارض متزامن. أعد تحميل الصفحة ثم حاول مجددًا."),
            };
        }

        return api.ErrorCode.ToUpperInvariant() switch
        {
            "TIMETABLE_GRADE_REASSIGNMENT_FAILED" => TimetableSaveResult.GradeReassignmentFailed(
                "تعذر تحديث إسناد الأساتذة في مسك النقط المرتبط بجدول الحصص. أعد مراجعة النقط قبل الحفظ."),
            "YEAR_CLOSED" => TimetableSaveResult.ClosedYear(
                "السنة الدراسية مغلقة ولا تقبل التعديل."),
            "TERM_CLOSED" => TimetableSaveResult.ClosedYear(
                "الفترة الدراسية مغلقة أمام تعديل النقط."),
            _ => TimetableSaveResult.ValidationFailed(new TimetableValidationResult(
            [
                new TimetableViolation(
                    TimetableViolationKind.MissingRequiredValue,
                    ViolationSeverity.Blocking,
                    "تعذر حفظ جدول الحصص لوجود تعارضات أو مخالفات تمنع الحفظ."),
            ])),
        };
    }

    private void PublishConfigVersion(ITimetableRedistributionClient client, PilotSessionState.RequestScope activeScope)
    {
        if (client is TimetableRedistributionClient httpClient && httpClient.HasObservedConfigVersion)
        {
            _sessionState.ObserveConfigVersion(activeScope, httpClient.LastObservedConfigVersion);
        }
    }

    private ITimetableRedistributionClient GetOrCreateClient()
    {
        Uri baseUri = _sessionState.ServerBaseUri
            ?? throw new BusinessRuleException("عنوان خادم الجلسة غير معروف.", "PILOT_SERVER_URI_REQUIRED");

        string cacheKey = baseUri.AbsoluteUri;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_clients.TryGetValue(cacheKey, out ITimetableRedistributionClient? existing))
            {
                existing = _clientFactory(baseUri);
                _clients[cacheKey] = existing;
            }

            return existing;
        }
    }

    private TimetableRedistributionClient CreateDefaultClient(Uri serverUri)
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

        return new TimetableRedistributionClient(httpClient);
    }

    private static OtherCycleOccupancy FromDto(OtherCycleOccupancyDto? dto)
    {
        if (dto is null)
        {
            return OtherCycleOccupancy.Empty;
        }

        return new OtherCycleOccupancy(
            teacherSlots: dto.TeacherSlots?.Select(s => new OtherCycleTeacherSlot(
                s.CycleCode,
                s.Day,
                Enum.IsDefined((DayPeriod)s.Period) ? (DayPeriod)s.Period : DayPeriod.Morning,
                s.SlotKey,
                s.TeacherId,
                s.TeacherKey,
                s.TeacherDisplayName,
                s.ActivityId,
                s.SourceActivityId,
                s.SubjectName,
                s.ClassName,
                s.Room,
                s.SourceDocumentHash)),
            roomSlots: dto.RoomSlots?.Select(r => new OtherCycleRoomSlot(
                r.CycleCode,
                r.Day,
                Enum.IsDefined((DayPeriod)r.Period) ? (DayPeriod)r.Period : DayPeriod.Morning,
                r.SlotKey,
                r.NormalizedRoomKey,
                r.OriginalRoomLabel,
                r.ActivityId,
                r.TeacherKey,
                r.SubjectName,
                r.ClassName)),
            incompleteCheckDiagnostics: dto.IncompleteCheckDiagnostics?.Select(d => new TimetableValidationDiagnostic(
                d.Code,
                d.Message,
                d.IsIncompleteCheck,
                d.CycleCode,
                d.TeacherKey,
                d.Room)),
            activeCycleCodes: dto.ActiveCycleCodes);
    }

    private static OtherCycleOccupancyDto ToDto(OtherCycleOccupancy occupancy) =>
        new(
            TeacherSlots: occupancy.TeacherSlots.Select(s => new OtherCycleTeacherSlotDto(
                s.CycleCode,
                s.Day,
                (int)s.Period,
                s.SlotKey,
                s.TeacherId,
                s.TeacherKey,
                s.TeacherDisplayName,
                s.ActivityId,
                s.SourceActivityId,
                s.SubjectName,
                s.ClassName,
                s.Room,
                s.SourceDocumentHash)).ToArray(),
            RoomSlots: occupancy.RoomSlots.Select(r => new OtherCycleRoomSlotDto(
                r.CycleCode,
                r.Day,
                (int)r.Period,
                r.SlotKey,
                r.NormalizedRoomKey,
                r.OriginalRoomLabel,
                r.ActivityId,
                r.TeacherKey,
                r.SubjectName,
                r.ClassName)).ToArray(),
            IncompleteCheckDiagnostics: occupancy.IncompleteCheckDiagnostics.Select(d => new TimetableDiagnosticDto(
                d.Code,
                d.Message,
                d.IsIncompleteCheck,
                d.CycleCode,
                d.TeacherKey,
                d.Room)).ToArray(),
            ActiveCycleCodes: occupancy.ActiveCycleCodes.ToArray());

    private static TimetableGradeSyncIntentDto ToDto(TimetableGradeSyncIntent intent) =>
        new(
            intent.Id,
            intent.ClassName,
            intent.SubjectCode,
            intent.OldTeacherKey,
            intent.NewTeacherKey,
            intent.Semesters,
            intent.RecordsCount,
            intent.Timestamp,
            intent.SubjectName,
            intent.OldTeacherName,
            intent.NewTeacherName,
            intent.Details,
            intent.OldTeacherId,
            intent.NewTeacherId,
            intent.PreviewedGradeIds,
            intent.AttributableStudentCodes,
            intent.IsSubgroupExcluded,
            intent.ExclusionReason);
}

/// <summary>
/// Adapter exposing <see cref="IPilotTimetableRedistributionGateway.SaveAsync"/> as an
/// <see cref="ITimetableSaveService"/> so <see cref="TimetableWorkspace.SaveAsync"/> updates
/// revision, generation, dirty state, and undo checkpoints seamlessly in Pilot mode.
/// </summary>
internal sealed class PilotTimetableRedistributionSaveService(IPilotTimetableRedistributionGateway gateway)
    : ITimetableSaveService
{
    private readonly IPilotTimetableRedistributionGateway _gateway =
        gateway ?? throw new ArgumentNullException(nameof(gateway));

    public Task<TimetableSaveResult> SaveAsync(TimetableSaveRequest request, CancellationToken ct = default) =>
        _gateway.SaveAsync(request, ct);
}
