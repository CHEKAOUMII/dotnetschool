using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Application.Grades;
using Pencil2.Application.Grading;
using Pencil2.Application.Staff;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;

namespace Pencil2.Application.ImportCenter.Fet;

public sealed record FetSubjectOption(
    string Code,
    string Label,
    int LessonCount,
    bool IsTeacherSubject = true);

public sealed record FetTeacherCandidate(
    int TeacherId,
    string FullName,
    string? Subject,
    string Group,
    string? GroupSubject,
    string? SubjectCode = null,
    double? Score = null);

public sealed record FetUnresolvedTeacher(
    string Key,
    string SourceName,
    string MatchStatus,
    IReadOnlyList<string> Subjects,
    IReadOnlyList<string> Classes,
    IReadOnlyList<FetTeacherCandidate> Candidates,
    IReadOnlyList<FetSubjectOption>? SubjectOptions = null,
    int? PreselectedTeacherId = null,
    bool IsTemporaryName = false)
{
    public string? PrimarySubjectCode => SubjectOptions?.FirstOrDefault(o => o.IsTeacherSubject)?.Code;
    public string? PrimarySubjectLabel => SubjectOptions?.FirstOrDefault(o => o.IsTeacherSubject)?.Label;
}

public sealed record FetTeacherReview(
    string SchoolYear, string CycleCode, long ActorUserId, int Revision, string GenerationId,
    CorrectionSessionStamp? SessionStamp);

public sealed record FetTeacherMappingReport(
    IReadOnlyList<FetUnresolvedTeacher> Items, FetTeacherReview? Review);

public sealed class FetTeacherMappingConflictException(
    string sourceName,
    string existingTeacherName)
    : InvalidOperationException($"FET alias '{sourceName}' already belongs to '{existingTeacherName}'.")
{
    public string SourceName { get; } = sourceName;
    public string ExistingTeacherName { get; } = existingTeacherName;
}

/// <summary>Reviews unresolved FET names and saves explicit teacher aliases per school year.</summary>
public sealed class FetTeacherMappingService
{
    private const string ManualAliasSource = "manual:fet";
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };
    private static readonly Regex SubgroupSuffix = new(
        @":G\d+$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private readonly ITeacherImportStore _teacherStore;
    private readonly ITimetableDataStore _timetableStore;
    private readonly ISchoolYearProvider _schoolYearProvider;
    private readonly IActorProvider _actorProvider;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IImportLifecycleAuditSink _auditSink;
    private readonly ISubjectAliasStore? _subjectAliasStore;
    private readonly IAcademicWriteGuard _guard;

    private sealed record MappingDestination(
        string SchoolYear, string CycleCode, long ActorUserId, CorrectionSessionStamp? SessionStamp);

    private sealed record TeacherDirectory(
        IReadOnlyList<Teacher> Teachers,
        IReadOnlyList<TeacherAlias> Aliases,
        Dictionary<int, Teacher> ById);

    private sealed record SavedTeacherMetadata(
        string SourceName,
        string MatchStatus,
        int? TeacherId,
        IReadOnlyList<int> CandidateTeacherIds);

    private sealed record SavedFetDocument(
        JsonObject Root,
        JsonObject TeacherMetadataByKey,
        JsonArray UnresolvedKeys,
        Dictionary<string, JsonObject> TeachersByKey,
        Dictionary<string, SavedTeacherMetadata> MetadataByKey,
        IReadOnlyList<string> UnresolvedTeacherKeys,
        HashSet<string> UnresolvedKeySet,
        int Revision = 1,
        string GenerationId = "",
        string? PolicyJson = null);

    private sealed record PendingTeacherMapping(
        string Key,
        string SourceName,
        Teacher Teacher,
        int? OldTeacherId = null,
        int? ExistingAliasId = null,
        TeacherAlias? ExistingAlias = null,
        int? DocumentTeacherId = null);

    private sealed record SlotContext(IReadOnlyList<string> Subjects, IReadOnlyList<string> Classes);

    private readonly IFetMappingCorrectionPlanScope _planScope;

    public FetTeacherMappingService(
        ITeacherImportStore teacherStore,
        ITimetableDataStore timetableStore,
        ISchoolYearProvider schoolYearProvider,
        IActorProvider actorProvider,
        IUnitOfWork unitOfWork,
        IImportLifecycleAuditSink auditSink,
        ISubjectAliasStore? subjectAliasStore = null,
        IAcademicWriteGuard? guard = null,
        IFetMappingCorrectionPlanScope? planScope = null)
    {
        ArgumentNullException.ThrowIfNull(teacherStore);
        ArgumentNullException.ThrowIfNull(timetableStore);
        ArgumentNullException.ThrowIfNull(schoolYearProvider);
        ArgumentNullException.ThrowIfNull(actorProvider);
        ArgumentNullException.ThrowIfNull(unitOfWork);
        ArgumentNullException.ThrowIfNull(auditSink);
        _teacherStore = teacherStore;
        _timetableStore = timetableStore;
        _schoolYearProvider = schoolYearProvider;
        _actorProvider = actorProvider;
        _unitOfWork = unitOfWork;
        _auditSink = auditSink;
        _subjectAliasStore = subjectAliasStore;
        _guard = guard ?? new AcademicWriteGuard(actorProvider, () => PermissiveSchoolYearCalendarSnapshot.Instance);
        _planScope = planScope ?? NullFetMappingCorrectionPlanScope.Instance;
    }

    public async Task<IReadOnlyList<FetUnresolvedTeacher>> GetUnresolvedAsync(
        CancellationToken ct = default) =>
        (await GetReviewAsync(null, includeResolved: false, ct).ConfigureAwait(false)).Items;

    public async Task<IReadOnlyList<FetUnresolvedTeacher>> GetUnresolvedAsync(
        FetMappingReadData snapshot, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return (await GetReviewAsync(snapshot, includeResolved: false, ct).ConfigureAwait(false)).Items;
    }

    public Task<FetTeacherMappingReport> GetReviewAsync(
        FetMappingReadData? snapshot, CancellationToken ct) =>
        GetReviewAsync(snapshot, includeResolved: false, ct);

    public async Task<FetTeacherMappingReport> GetReviewAsync(
        FetMappingReadData? snapshot = null,
        bool includeResolved = false,
        CancellationToken ct = default)
    {
        MappingDestination? destination = await GetReadableDestinationAsync(ct).ConfigureAwait(true);
        if (destination is null)
        {
            return new FetTeacherMappingReport([], null);
        }

        if (snapshot is not null && (destination.SchoolYear != snapshot.SchoolYear
            || !string.Equals(destination.CycleCode, snapshot.CycleCode, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException("The FET mapping snapshot no longer matches the active destination.");
        }

        return await Task.Run(() => ReadUnresolvedAsync(destination, snapshot, includeResolved, ct), ct).ConfigureAwait(false);
    }

    private async Task<FetTeacherMappingReport> ReadUnresolvedAsync(
        MappingDestination destination, FetMappingReadData? snapshot, bool includeResolved, CancellationToken ct)
    {
        TimetableDataRow? timetable = snapshot is not null
            ? snapshot.Timetable
            : await _timetableStore.GetAsync(destination.SchoolYear, destination.CycleCode, ct).ConfigureAwait(false);
        if (timetable is null)
        {
            return new FetTeacherMappingReport([], null);
        }

        SavedFetDocument savedDocument = ValidateSavedDocument(ParseObject(timetable.DataJson));
        IReadOnlyList<FetUnresolvedTeacher> items = [];
        if (savedDocument.UnresolvedTeacherKeys.Count > 0 || includeResolved)
        {
            TeacherDirectory directory = await LoadTeacherDirectoryAsync(destination.SchoolYear, ct, snapshot?.Teachers)
                .ConfigureAwait(false);
            IReadOnlyList<SubjectAlias> aliases = _subjectAliasStore is not null
                ? await _subjectAliasStore.ListByCycleAsync(destination.CycleCode, ct).ConfigureAwait(false)
                : [];
            items = BuildUnresolvedTeachers(savedDocument, directory, aliases, includeResolved);
        }

        if (await GetReadableDestinationAsync(ct).ConfigureAwait(false) != destination)
        {
            throw new InvalidOperationException("The FET mapping destination changed during review.");
        }

        return new FetTeacherMappingReport(items, new FetTeacherReview(
            destination.SchoolYear, destination.CycleCode, destination.ActorUserId,
            timetable.Revision, timetable.GenerationId, destination.SessionStamp));
    }

    public async Task SaveAsync(
        IReadOnlyList<(string Key, int TeacherId)> mappings,
        FetTeacherReview review,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(mappings);
        ArgumentNullException.ThrowIfNull(review);
        if (mappings.Count == 0)
        {
            return;
        }

        MappingDestination destination = await GetWritableDestinationAsync(ct).ConfigureAwait(false);
        RequireReviewDestination(review, destination);
        var capturedMappings = mappings.ToArray();
        ValidateMappings(capturedMappings);
        await _unitOfWork.ExecuteAsync(
            token => SaveMappingsWithinUnitOfWorkAsync(capturedMappings, destination, review, token),
            ct).ConfigureAwait(false);
    }

    public async Task<FetTeacherCorrectionRequest> CaptureCorrectionAsync(
        IReadOnlyList<(string Key, int TeacherId)> mappings,
        FetTeacherReview review,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(mappings);
        ArgumentNullException.ThrowIfNull(review);
        if (mappings.Count == 0)
        {
            throw new ArgumentException("At least one teacher mapping is required.", nameof(mappings));
        }

        MappingDestination? destination = await GetReadableDestinationAsync(ct).ConfigureAwait(false);
        if (destination is null)
        {
            throw new InvalidOperationException("No active school year is available for FET teacher mapping.");
        }

        RequireReviewDestination(review, destination);
        var capturedMappings = mappings.ToArray();
        ValidateMappings(capturedMappings);

        TimetableDataRow? timetable = await _timetableStore
            .GetAsync(destination.SchoolYear, destination.CycleCode, ct)
            .ConfigureAwait(false);
        if (timetable is null || string.IsNullOrWhiteSpace(timetable.DataJson))
        {
            throw new InvalidOperationException("The active FET timetable is no longer available.");
        }

        if (timetable.Revision != review.Revision || timetable.GenerationId != review.GenerationId)
        {
            throw new InvalidOperationException("The FET timetable changed since the teacher mapping review.");
        }

        string dataHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(timetable.DataJson)));
        SavedFetDocument document = ValidateSavedDocument(ParseObject(timetable.DataJson));
        TeacherDirectory directory = await LoadTeacherDirectoryAsync(destination.SchoolYear, ct)
            .ConfigureAwait(false);

        List<PendingTeacherMapping> pending = BuildPendingMappings(
            capturedMappings,
            document,
            directory,
            destination.SchoolYear,
            isCorrection: true);

        IReadOnlyList<FetTeacherMappingEntry> entries = Array.AsReadOnly(pending.Select(p =>
            new FetTeacherMappingEntry(
                p.Key,
                p.SourceName,
                p.Teacher.Id,
                p.Teacher.FullName,
                p.DocumentTeacherId,
                p.DocumentTeacherId.HasValue && directory.ById.TryGetValue(p.DocumentTeacherId.Value, out var ot) ? ot.FullName : null,
                p.ExistingAliasId,
                p.ExistingAlias?.AliasName,
                p.ExistingAlias?.AliasNormalized,
                p.ExistingAlias?.Source,
                p.ExistingAlias?.NormalizerVersion,
                p.ExistingAlias?.DeletedAt is not null,
                p.ExistingAlias?.TeacherId,
                p.ExistingAlias?.CreatedAt,
                p.ExistingAlias?.UpdatedAt,
                p.ExistingAlias?.DeletedAt)).ToArray());

        return new FetTeacherCorrectionRequest(
            destination.SchoolYear,
            destination.CycleCode,
            entries,
            timetable.Revision,
            timetable.GenerationId,
            dataHash,
            string.Empty,
            timetable.UpdatedAt);
    }

    public async Task CorrectHistoricalMappingsAsync(
        FetTeacherCorrectionRequest request,
        FetTeacherReview review,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(review);

        ConfirmedCorrection? correction = ConfirmedCorrection.Current;
        if (correction is null)
        {
            throw new InvalidOperationException("No active correction confirmation is present.");
        }
        correction.RequireValid();

        CorrectionOperation operation = FetMappingCorrection.ForTeacher(request, review.CycleCode);
        if (!correction.Matches(operation) || correction.Reason != request.Reason)
        {
            throw new InvalidOperationException("The correction confirmation does not match the teacher mapping request.");
        }

        MappingDestination destination = await GetWritableDestinationAsync(ct, FetMappingCorrection.TeacherOperation)
            .ConfigureAwait(false);
        RequireReviewDestination(review, destination);

        if (request.SchoolYear != destination.SchoolYear || request.CycleCode != destination.CycleCode)
        {
            throw new InvalidOperationException("The correction request destination does not match the active destination.");
        }

        await _unitOfWork.ExecuteAsync(
            token => CorrectTeacherMappingsWithinUnitOfWorkAsync(request, destination, review, correction, token),
            ct).ConfigureAwait(false);
    }

    private async Task<MappingDestination?> GetReadableDestinationAsync(CancellationToken ct)
    {
        ActorContext actor = _actorProvider.Current;
        AccessPolicy.Require(actor, Capability.PageView("settings-imports"));
        string cycle = AccessPolicy.RequireCycle(actor);
        string? activeYear = await _schoolYearProvider.GetActiveAsync(ct).ConfigureAwait(false);
        string year = activeYear?.Trim() ?? string.Empty;
        return year.Length == 0
            ? null
            : new MappingDestination(year, cycle, actor.UserId,
                (_actorProvider as ICorrectionSession)?.CorrectionStamp);
    }

    private async Task<MappingDestination> GetWritableDestinationAsync(CancellationToken ct, string? operation = null)
    {
        ActorContext actor = _actorProvider.Current;
        AccessPolicy.Require(actor, Capability.ImportWrite);
        string cycle = AccessPolicy.RequireCycle(actor);
        string? activeYear = await _schoolYearProvider.GetActiveAsync(ct).ConfigureAwait(false);
        string year = activeYear?.Trim() ?? string.Empty;
        if (year.Length == 0)
        {
            throw new InvalidOperationException("No active school year is available for FET teacher mapping.");
        }

        // Closed-year guard enforcement
        _guard.Require(new AcademicWriteIntent(Capability.ImportWrite, year, Operation: operation));

        return new MappingDestination(year, cycle, actor.UserId,
            (_actorProvider as ICorrectionSession)?.CorrectionStamp);
    }

    private static void RequireReviewDestination(FetTeacherReview review, MappingDestination destination)
    {
        if (review.SchoolYear != destination.SchoolYear || review.CycleCode != destination.CycleCode
            || review.ActorUserId != destination.ActorUserId || review.SessionStamp != destination.SessionStamp)
        {
            throw new InvalidOperationException("The FET teacher review no longer matches the destination.");
        }
    }

    private static void ValidateMappings(IReadOnlyList<(string Key, int TeacherId)> mappings)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var teacherIds = new HashSet<int>();
        foreach ((string key, int teacherId) in mappings)
        {
            string normalizedKey = key?.Trim() ?? string.Empty;
            if (normalizedKey.Length == 0 || teacherId <= 0 || !keys.Add(normalizedKey) || !teacherIds.Add(teacherId))
            {
                throw new ArgumentException(
                    "Mappings must contain unique keys and unique positive teacher ids.",
                    nameof(mappings));
            }
        }
    }

    private async Task SaveMappingsWithinUnitOfWorkAsync(
        IReadOnlyList<(string Key, int TeacherId)> mappings,
        MappingDestination destination,
        FetTeacherReview review,
        CancellationToken ct)
    {
        if (await GetWritableDestinationAsync(ct).ConfigureAwait(false) != destination)
        {
            throw new InvalidOperationException("The FET mapping destination changed during the operation.");
        }

        SavedFetDocument document = await LoadSavedDocumentAsync(destination, ct).ConfigureAwait(false);
        if (document.Revision != review.Revision || document.GenerationId != review.GenerationId)
        {
            throw new InvalidOperationException("The FET timetable changed since the teacher mapping review.");
        }
        TeacherDirectory directory = await LoadTeacherDirectoryAsync(destination.SchoolYear, ct)
            .ConfigureAwait(false);
        List<PendingTeacherMapping> pending = BuildPendingMappings(
            mappings,
            document,
            directory,
            destination.SchoolYear,
            isCorrection: false);

        await ApplyMappingsAsync(pending, document, destination, ct).ConfigureAwait(false);
        await SaveDocumentAndAuditAsync(document, pending.Count, destination, ct).ConfigureAwait(false);
        if (await GetWritableDestinationAsync(ct).ConfigureAwait(false) != destination)
        {
            throw new InvalidOperationException("The FET mapping destination changed during the operation.");
        }
    }

    private async Task CorrectTeacherMappingsWithinUnitOfWorkAsync(
        FetTeacherCorrectionRequest request,
        MappingDestination destination,
        FetTeacherReview review,
        ConfirmedCorrection correction,
        CancellationToken ct)
    {
        correction.RequireValid();
        MappingDestination confirmed = await GetWritableDestinationAsync(ct, FetMappingCorrection.TeacherOperation)
            .ConfigureAwait(false);
        if (confirmed != destination)
        {
            throw new InvalidOperationException("The write destination changed during the mapping operation; nothing was saved.");
        }

        TimetableDataRow? timetable = await _timetableStore
            .GetAsync(destination.SchoolYear, destination.CycleCode, ct)
            .ConfigureAwait(false);
        if (timetable is null || string.IsNullOrWhiteSpace(timetable.DataJson))
        {
            throw new InvalidOperationException("The active FET timetable is no longer available.");
        }

        if (timetable.Revision != request.ExpectedRevision || timetable.GenerationId != request.ExpectedGenerationId
            || timetable.UpdatedAt != request.ExpectedTimetableUpdatedAt)
        {
            throw new InvalidOperationException("The FET timetable changed since the correction was prepared.");
        }

        string currentHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(timetable.DataJson)));
        if (currentHash != request.ExpectedDataHash)
        {
            throw new InvalidOperationException("The FET timetable content changed since the correction was prepared.");
        }

        SavedFetDocument document = ValidateSavedDocument(ParseObject(timetable.DataJson)) with
        {
            Revision = timetable.Revision,
            GenerationId = timetable.GenerationId,
            PolicyJson = timetable.PolicyJson,
        };

        TeacherDirectory directory = await LoadTeacherDirectoryAsync(destination.SchoolYear, ct)
            .ConfigureAwait(false);

        var mappings = request.Mappings.Select(m => (m.Key, m.TeacherId)).ToArray();
        ValidateMappings(mappings);

        List<PendingTeacherMapping> pending = BuildPendingMappings(
            mappings,
            document,
            directory,
            destination.SchoolYear,
            isCorrection: true);

        foreach (FetTeacherMappingEntry entry in request.Mappings)
        {
            PendingTeacherMapping match = pending.Single(p => p.Key == entry.Key.Trim());
            if (match.SourceName != entry.SourceName
                || match.Teacher.Id != entry.TeacherId
                || match.Teacher.FullName != entry.TeacherName
                || match.DocumentTeacherId != entry.PreviousTeacherId
                || entry.PreviousTeacherName != (entry.PreviousTeacherId is int previousId
                    && directory.ById.TryGetValue(previousId, out Teacher? previousTeacher) ? previousTeacher.FullName : null)
                || match.ExistingAliasId != entry.ExistingAliasId)
            {
                throw new InvalidOperationException("The correction request does not match the persisted FET state.");
            }

            TeacherAlias? persisted = match.ExistingAlias;
            if (persisted is null)
            {
                if (entry.ExistingAliasName is not null || entry.ExistingAliasNormalized is not null
                    || entry.ExistingAliasSource is not null || entry.ExistingAliasNormalizerVersion.HasValue
                    || entry.ExistingAliasDeleted || entry.ExistingAliasTeacherId.HasValue
                    || entry.ExistingAliasCreatedAt.HasValue || entry.ExistingAliasUpdatedAt.HasValue
                    || entry.ExistingAliasDeletedAt.HasValue)
                {
                    throw new InvalidOperationException("The correction request does not match the persisted FET state.");
                }
            }
            else if (entry.ExistingAliasName != persisted.AliasName
                || entry.ExistingAliasNormalized != persisted.AliasNormalized
                || entry.ExistingAliasSource != persisted.Source
                || entry.ExistingAliasNormalizerVersion != persisted.NormalizerVersion
                || entry.ExistingAliasDeleted != (persisted.DeletedAt is not null)
                || entry.ExistingAliasTeacherId != persisted.TeacherId
                || entry.ExistingAliasCreatedAt != persisted.CreatedAt
                || entry.ExistingAliasUpdatedAt != persisted.UpdatedAt
                || entry.ExistingAliasDeletedAt != persisted.DeletedAt
                || persisted.SchoolYear != destination.SchoolYear)
            {
                throw new InvalidOperationException("The correction request does not match the persisted FET state.");
            }
        }

        string originalDataJson = timetable.DataJson;

        // Apply mappings to clone to compute exact deterministic expectedDataJson
        SavedFetDocument expectedDoc = ValidateSavedDocument(ParseObject(originalDataJson)) with
        {
            Revision = timetable.Revision,
            GenerationId = timetable.GenerationId,
            PolicyJson = timetable.PolicyJson,
        };
        foreach (PendingTeacherMapping m in pending)
        {
            if (expectedDoc.UnresolvedKeySet.Contains(m.Key))
            {
                RemoveUnresolvedKey(expectedDoc, m.Key);
            }
            PatchTeacherArray(expectedDoc, m);
            PatchTeacherMetadata(RequireObjectEntry(expectedDoc.TeacherMetadataByKey, m.Key), m);
        }
        string expectedDataJson = expectedDoc.Root.ToJsonString(JsonOptions);
        string expectedNewHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(expectedDataJson)));

        string beforeJson = JsonSerializer.Serialize(new
        {
            revision = timetable.Revision,
            generationId = timetable.GenerationId,
            timetableHash = currentHash,
            unresolvedTeacherKeys = document.UnresolvedTeacherKeys,
            mappings = pending.Select(p => new
            {
                key = p.Key,
                sourceName = p.SourceName,
                previousTeacherId = p.OldTeacherId,
                previousMatchStatus = document.MetadataByKey.TryGetValue(p.Key, out var m2) ? m2.MatchStatus : null,
            }).ToArray(),
        }, JsonOptions);

        string afterJson = JsonSerializer.Serialize(new
        {
            revision = timetable.Revision + 1,
            generationId = timetable.GenerationId,
            timetableHash = expectedNewHash,
            mappings = pending.Select(p => new
            {
                key = p.Key,
                sourceName = p.SourceName,
                teacherId = p.Teacher.Id,
                teacherName = p.Teacher.FullName,
            }).ToArray(),
        }, JsonOptions);

        var frozenAliases = request.Mappings.ToDictionary(m => m.Key.Trim(), StringComparer.Ordinal);
        var planAliases = pending.Select(p =>
        {
            FetTeacherMappingEntry frozen = frozenAliases[p.Key];
            return new FetTeacherMappingPlanItem(p.Teacher.Id, p.SourceName, frozen.ExistingAliasTeacherId, p.ExistingAliasId,
                frozen.ExistingAliasName, frozen.ExistingAliasNormalized, frozen.ExistingAliasSource,
                frozen.ExistingAliasNormalizerVersion, frozen.ExistingAliasDeleted, frozen.ExistingAliasTeacherId,
                frozen.ExistingAliasCreatedAt, frozen.ExistingAliasUpdatedAt, frozen.ExistingAliasDeletedAt);
        }).ToList();

        CorrectionOperation operation = FetMappingCorrection.ForTeacher(request, destination.CycleCode);

        await _planScope.ExecuteAtomicallyAsync(async () =>
        {
        using (_planScope.EnterTeacherPlan(
            operation,
            correction.Reason,
            destination.SchoolYear,
            destination.CycleCode,
            destination.ActorUserId,
            timetable.Id,
            timetable.Revision + 1,
            timetable.GenerationId,
            timetable.PolicyJson,
            originalDataJson,
            expectedDataJson,
            request.ExpectedTimetableUpdatedAt!.Value,
            planAliases,
            beforeJson,
            afterJson))
        {
            await ApplyMappingsAsync(pending, document, destination, ct).ConfigureAwait(false);

            await _timetableStore.UpsertAsync(
                destination.SchoolYear,
                destination.CycleCode,
                document.Root.ToJsonString(JsonOptions),
                expectedRevision: document.Revision,
                expectedGenerationId: document.GenerationId,
                policyJson: document.PolicyJson,
                ct: ct).ConfigureAwait(false);

            await _auditSink.RecordFetTeacherMappingCorrectionAsync(
                destination.SchoolYear,
                destination.CycleCode,
                destination.ActorUserId,
                correction.Reason,
                beforeJson,
                afterJson,
                ct).ConfigureAwait(false);

            await _planScope.RequireCompletedAsync(ct).ConfigureAwait(false);
        }
        }, ct).ConfigureAwait(false);

        RequireReviewDestination(review, await GetWritableDestinationAsync(ct, FetMappingCorrection.TeacherOperation).ConfigureAwait(false));
    }

    private async Task<SavedFetDocument> LoadSavedDocumentAsync(
        MappingDestination destination,
        CancellationToken ct)
    {
        TimetableDataRow? timetable = await _timetableStore
            .GetAsync(destination.SchoolYear, destination.CycleCode, ct)
            .ConfigureAwait(false);
        if (timetable is null)
        {
            throw new InvalidOperationException("The active FET timetable is no longer available.");
        }

        return ValidateSavedDocument(ParseObject(timetable.DataJson)) with
        {
            Revision = timetable.Revision,
            GenerationId = timetable.GenerationId,
            PolicyJson = timetable.PolicyJson,
        };
    }

    private async Task<TeacherDirectory> LoadTeacherDirectoryAsync(
        string schoolYear, CancellationToken ct, IReadOnlyList<Teacher>? snapshot = null)
    {
        IReadOnlyList<Teacher> teachers = snapshot
            ?? await _teacherStore.ListByYearAsync(schoolYear, ct).ConfigureAwait(false);
        IReadOnlyList<TeacherAlias> aliases = await _teacherStore
            .ListAliasesAsync(schoolYear, ct)
            .ConfigureAwait(false);
        Teacher[] activeTeachers = teachers
            .Where(teacher => teacher.DeletedAt is null)
            .GroupBy(teacher => teacher.Id)
            .Select(group => group.First())
            .ToArray();
        return new TeacherDirectory(
            activeTeachers,
            aliases,
            activeTeachers.ToDictionary(teacher => teacher.Id));
    }

    private static List<FetUnresolvedTeacher> BuildUnresolvedTeachers(
        SavedFetDocument document,
        TeacherDirectory directory,
        IReadOnlyList<SubjectAlias>? aliases,
        bool includeResolved = false)
    {
        IEnumerable<string> keys = includeResolved
            ? document.MetadataByKey.Keys
            : document.UnresolvedTeacherKeys;

        var unresolved = new List<FetUnresolvedTeacher>();
        foreach (string key in keys)
        {
            unresolved.Add(BuildUnresolvedTeacher(key, document, directory, aliases));
        }

        return unresolved;
    }

    private static FetUnresolvedTeacher BuildUnresolvedTeacher(
        string key,
        SavedFetDocument document,
        TeacherDirectory directory,
        IReadOnlyList<SubjectAlias>? aliases)
    {
        SavedTeacherMetadata metadata = document.MetadataByKey[key];
        SlotContext slots = ReadSlotContext(document.Root, key);
        FetTeacherResolution resolution = FetTeacherResolver.Resolve(
            metadata.SourceName,
            directory.Teachers,
            directory.Aliases);

        List<FetSubjectOption> subjectOptions = ExtractTeacherSubjectOptions(key, document.Root, aliases);
        bool isTemporaryName = CheckIsTemporaryName(metadata.SourceName, aliases, out string? inferredSubjectCode);

        if (subjectOptions.Count == 0 && inferredSubjectCode is not null)
        {
            string label = SubjectCatalog.GetLabel(inferredSubjectCode) ?? inferredSubjectCode;
            subjectOptions.Add(new FetSubjectOption(inferredSubjectCode, label, 0, IsTeacherSubject: true));
        }

        string? primarySubjectCode = subjectOptions.FirstOrDefault(o => o.IsTeacherSubject)?.Code;
        string? primarySubjectLabel = subjectOptions.FirstOrDefault(o => o.IsTeacherSubject)?.Label;

        AppendInstitutionSubjectOptions(subjectOptions, directory.Teachers);

        List<FetTeacherCandidate> candidates = BuildCandidates(
            metadata,
            slots,
            resolution,
            directory,
            primarySubjectCode,
            primarySubjectLabel,
            isTemporaryName,
            out int? preselectedTeacherId);

        return new FetUnresolvedTeacher(
            key,
            metadata.SourceName,
            metadata.MatchStatus,
            slots.Subjects,
            slots.Classes,
            candidates,
            subjectOptions,
            preselectedTeacherId,
            isTemporaryName);
    }

    private static List<FetTeacherCandidate> BuildCandidates(
        SavedTeacherMetadata metadata,
        SlotContext slots,
        FetTeacherResolution resolution,
        TeacherDirectory directory,
        string? primarySubjectCode,
        string? primarySubjectLabel,
        bool isTemporaryName,
        out int? preselectedTeacherId)
    {
        var candidates = new CandidateBuilder(
            directory,
            metadata.SourceName,
            primarySubjectCode,
            primarySubjectLabel,
            isTemporaryName);

        if (metadata.TeacherId.HasValue)
        {
            candidates.AddAutomatic([metadata.TeacherId.Value]);
        }
        candidates.AddAutomatic(resolution.CandidateTeacherIds.Concat(metadata.CandidateTeacherIds));
        candidates.AddSuggested();

        bool restrictToCinless = HasUnmatchedCin(metadata.SourceName, directory.Teachers);
        candidates.AddSameSubject(restrictToCinless);
        candidates.AddUnclassified();
        candidates.AddOther();

        preselectedTeacherId = metadata.TeacherId ?? candidates.PreselectedTeacherId;
        return candidates.Items;
    }

    private static bool CheckIsTemporaryName(
        string sourceName,
        IReadOnlyList<SubjectAlias>? aliases,
        out string? inferredSubjectCode)
    {
        inferredSubjectCode = null;
        string trimmed = sourceName.Trim();
        string stripped = FetSubjectResolver.StripTrailingDigits(trimmed);
        if (stripped.Length > 0 && stripped.Length < trimmed.Length)
        {
            FetSubjectResolution fullRes = FetSubjectResolver.Resolve(trimmed, aliases);
            if (fullRes.SubjectCode is not null)
            {
                inferredSubjectCode = fullRes.SubjectCode;
                return true;
            }

            FetSubjectResolution res = FetSubjectResolver.Resolve(stripped, aliases);
            string? code = res.SubjectCode ?? res.SuggestedCode ?? fullRes.SuggestedCode;
            if (code is not null)
            {
                inferredSubjectCode = code;
                return true;
            }
        }

        return false;
    }

    private static void AppendInstitutionSubjectOptions(
        List<FetSubjectOption> subjectOptions,
        IReadOnlyList<Teacher> teachers)
    {
        HashSet<string> existingCodes = subjectOptions
            .Select(o => o.Code)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        CultureInfo arCulture = CultureInfo.GetCultureInfo("ar");
        StringComparer arabicComparer = StringComparer.Create(arCulture, false);
        var extra = new List<FetSubjectOption>();

        foreach (Teacher teacher in teachers)
        {
            string? code = GetTeacherSubjectCode(teacher);
            if (code is not null && existingCodes.Add(code))
            {
                string label = SubjectCatalog.GetLabel(code) ?? code;
                extra.Add(new FetSubjectOption(code, label, 0, IsTeacherSubject: false));
            }
        }

        extra.Sort((a, b) => arabicComparer.Compare(a.Label, b.Label));
        subjectOptions.AddRange(extra);
    }

    private static List<FetSubjectOption> ExtractTeacherSubjectOptions(
        string key,
        JsonObject root,
        IReadOnlyList<SubjectAlias>? aliases)
    {
        var countsByCode = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        JsonObject? subjectMeta = root.TryGetPropertyValue("subjectMetaBySource", out JsonNode? smNode)
            && smNode is JsonObject smObj ? smObj : null;

        if (root.TryGetPropertyValue("timetables", out JsonNode? ttNode)
            && ttNode is JsonObject timetables
            && timetables.TryGetPropertyValue(key, out JsonNode? teacherTtNode)
            && teacherTtNode is JsonObject days)
        {
            foreach ((_, JsonNode? dayNode) in days)
            {
                if (dayNode is not JsonObject periods)
                {
                    continue;
                }

                CountLessonsInPeriod(periods["morning"], countsByCode, subjectMeta, aliases);
                CountLessonsInPeriod(periods["afternoon"], countsByCode, subjectMeta, aliases);
            }
        }

        CultureInfo arCulture = CultureInfo.GetCultureInfo("ar");
        var options = new List<FetSubjectOption>();

        foreach ((string code, int count) in countsByCode)
        {
            string label = SubjectCatalog.GetLabel(code) ?? code;
            options.Add(new FetSubjectOption(code, label, count));
        }

        return options
            .OrderByDescending(o => o.LessonCount)
            .ThenBy(o => o.Label, StringComparer.Create(arCulture, false))
            .ToList();
    }

    private static void CountLessonsInPeriod(
        JsonNode? periodNode,
        Dictionary<string, int> countsByCode,
        JsonObject? subjectMeta,
        IReadOnlyList<SubjectAlias>? aliases)
    {
        if (periodNode is not JsonObject slots)
        {
            return;
        }

        foreach ((_, JsonNode? slotNode) in slots)
        {
            if (slotNode is not JsonObject lesson)
            {
                continue;
            }

            string? subjectCode = lesson["subjectCode"]?.GetValue<string?>();
            string? rawSubject = lesson["subject"]?.GetValue<string?>();

            if (string.IsNullOrWhiteSpace(subjectCode) && !string.IsNullOrWhiteSpace(rawSubject))
            {
                if (subjectMeta is not null
                    && subjectMeta.TryGetPropertyValue(rawSubject, out JsonNode? metaNode)
                    && metaNode is JsonObject metaObj)
                {
                    subjectCode = metaObj["subjectCode"]?.GetValue<string?>();
                }

                if (string.IsNullOrWhiteSpace(subjectCode))
                {
                    FetSubjectResolution res = FetSubjectResolver.Resolve(rawSubject, aliases);
                    subjectCode = res.SubjectCode;
                }
            }

            if (!string.IsNullOrWhiteSpace(subjectCode))
            {
                countsByCode[subjectCode] = countsByCode.GetValueOrDefault(subjectCode) + 1;
            }
        }
    }

    private static bool HasUnmatchedCin(string sourceName, IReadOnlyList<Teacher> teachers)
    {
        string? sourceCode = TeacherCode.TryNormalizeCin(sourceName);
        return sourceCode is not null
            && !teachers.Any(teacher =>
                string.Equals(TeacherCode.TryNormalizeCin(teacher.Cin), sourceCode, StringComparison.Ordinal));
    }

    private static string? GetTeacherSubjectCode(Teacher teacher)
    {
        string? subj = string.IsNullOrWhiteSpace(teacher.SpecialtySubject)
            ? teacher.Subject
            : teacher.SpecialtySubject;
        return MassarSubjectAliases.ResolveCode(subj);
    }

    private static string? GetTeacherSubjectLabel(Teacher teacher)
    {
        string? subj = string.IsNullOrWhiteSpace(teacher.SpecialtySubject)
            ? teacher.Subject
            : teacher.SpecialtySubject;
        string? code = MassarSubjectAliases.ResolveCode(subj);
        if (code is not null && SubjectCatalog.GetLabel(code) is string catLabel)
        {
            return catLabel;
        }

        return string.IsNullOrWhiteSpace(subj) ? null : subj.Trim();
    }

    private sealed class CandidateBuilder(
        TeacherDirectory directory,
        string sourceName,
        string? primarySubjectCode,
        string? primarySubjectLabel,
        bool isTemporaryName)
    {
        private readonly HashSet<int> _included = [];
        public List<FetTeacherCandidate> Items { get; } = [];
        public int? PreselectedTeacherId { get; private set; }

        public void AddAutomatic(IEnumerable<int> teacherIds)
        {
            foreach (int teacherId in teacherIds.Distinct().Order())
            {
                if (directory.ById.TryGetValue(teacherId, out Teacher? teacher) && _included.Add(teacherId))
                {
                    string? code = GetTeacherSubjectCode(teacher);
                    string? subj = GetTeacherSubjectLabel(teacher);
                    Items.Add(new FetTeacherCandidate(teacher.Id, teacher.FullName, subj, "automatic", null, code, null));
                }
            }
        }

        public void AddSuggested()
        {
            if (isTemporaryName || string.IsNullOrWhiteSpace(primarySubjectCode))
            {
                return;
            }

            var list = new List<(Teacher Teacher, double Score)>();
            foreach (Teacher teacher in directory.Teachers)
            {
                if (_included.Contains(teacher.Id))
                {
                    continue;
                }

                string? code = GetTeacherSubjectCode(teacher);
                if (!string.Equals(code, primarySubjectCode, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                double score = ArabicNameSimilarity.Score(sourceName, teacher.FullName);
                if (score >= 0.6)
                {
                    list.Add((teacher, score));
                }
            }

            list.Sort((a, b) =>
            {
                int cmp = b.Score.CompareTo(a.Score);
                return cmp != 0 ? cmp : string.Compare(a.Teacher.FullName, b.Teacher.FullName, StringComparison.Ordinal);
            });

            if (list.Count >= 1 && list[0].Score >= 0.85)
            {
                if (list.Count == 1 || (list[0].Score - list[1].Score >= 0.15))
                {
                    PreselectedTeacherId = list[0].Teacher.Id;
                }
            }

            foreach (var (teacher, score) in list)
            {
                if (_included.Add(teacher.Id))
                {
                    string? code = GetTeacherSubjectCode(teacher);
                    string? subj = GetTeacherSubjectLabel(teacher);
                    Items.Add(new FetTeacherCandidate(teacher.Id, teacher.FullName, subj, "suggested", primarySubjectLabel, code, score));
                }
            }
        }

        public void AddSameSubject(bool onlyCinlessFirst)
        {
            if (string.IsNullOrWhiteSpace(primarySubjectCode))
            {
                return;
            }

            List<Teacher> matches = directory.Teachers
                .Where(teacher => !_included.Contains(teacher.Id))
                .Where(teacher => string.Equals(GetTeacherSubjectCode(teacher), primarySubjectCode, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (onlyCinlessFirst)
            {
                IOrderedEnumerable<Teacher> cinless = matches
                    .Where(t => string.IsNullOrWhiteSpace(t.Cin))
                    .OrderBy(t => t.FullName, StringComparer.Ordinal);

                foreach (Teacher teacher in cinless)
                {
                    if (_included.Add(teacher.Id))
                    {
                        string? code = GetTeacherSubjectCode(teacher);
                        string? subj = GetTeacherSubjectLabel(teacher);
                        Items.Add(new FetTeacherCandidate(teacher.Id, teacher.FullName, subj, "same-subject", primarySubjectLabel, code, null));
                    }
                }
            }

            IOrderedEnumerable<Teacher> remaining = matches
                .Where(t => !_included.Contains(t.Id))
                .OrderBy(t => t.FullName, StringComparer.Ordinal);

            foreach (Teacher teacher in remaining)
            {
                if (_included.Add(teacher.Id))
                {
                    string? code = GetTeacherSubjectCode(teacher);
                    string? subj = GetTeacherSubjectLabel(teacher);
                    Items.Add(new FetTeacherCandidate(teacher.Id, teacher.FullName, subj, "same-subject", primarySubjectLabel, code, null));
                }
            }
        }

        public void AddUnclassified()
        {
            IOrderedEnumerable<Teacher> unclassified = directory.Teachers
                .Where(teacher => !_included.Contains(teacher.Id))
                .Where(teacher => GetTeacherSubjectLabel(teacher) is null)
                .OrderBy(teacher => teacher.FullName, StringComparer.Ordinal);

            foreach (Teacher teacher in unclassified)
            {
                if (_included.Add(teacher.Id))
                {
                    Items.Add(new FetTeacherCandidate(teacher.Id, teacher.FullName, null, "unclassified", null, null, null));
                }
            }
        }

        public void AddOther()
        {
            CultureInfo arCulture = CultureInfo.GetCultureInfo("ar");
            IOrderedEnumerable<Teacher> other = directory.Teachers
                .Where(teacher => !_included.Contains(teacher.Id))
                .OrderBy(teacher => GetTeacherSubjectLabel(teacher) ?? string.Empty, StringComparer.Create(arCulture, false))
                .ThenBy(teacher => teacher.FullName, StringComparer.Ordinal);

            foreach (Teacher teacher in other)
            {
                if (_included.Add(teacher.Id))
                {
                    string? code = GetTeacherSubjectCode(teacher);
                    string? subj = GetTeacherSubjectLabel(teacher);
                    Items.Add(new FetTeacherCandidate(teacher.Id, teacher.FullName, subj, "other", subj, code, null));
                }
            }
        }
    }

    private static SavedFetDocument ValidateSavedDocument(JsonObject root)
    {
        JsonObject metadataByKey = RequireObjectProperty(root, "teacherMetaByKey");
        _ = RequireObjectProperty(root, "timetables");
        JsonArray teacherArray = RequireArrayProperty(root, "teachers");
        JsonArray unresolvedArray = RequireArrayProperty(root, "unresolvedTeacherKeys");
        Dictionary<string, JsonObject> teachersByKey = IndexTeacherArray(teacherArray);
        Dictionary<string, SavedTeacherMetadata> metadata = ReadTeacherMetadataMap(metadataByKey);
        EnsureTeacherEntriesMatch(metadata, teachersByKey);
        List<string> unresolvedKeys = ReadUniqueStringArray(unresolvedArray, "unresolvedTeacherKeys");
        HashSet<string> unresolvedKeySet = unresolvedKeys.ToHashSet(StringComparer.Ordinal);
        ValidateUnresolvedTeacherKeys(root, unresolvedKeys, metadata, teachersByKey);
        return new SavedFetDocument(
            root,
            metadataByKey,
            unresolvedArray,
            teachersByKey,
            metadata,
            unresolvedKeys,
            unresolvedKeySet);
    }

    private static Dictionary<string, JsonObject> IndexTeacherArray(JsonArray teachers)
    {
        var teachersByKey = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (JsonNode? node in teachers)
        {
            if (node is not JsonObject teacher)
            {
                throw new InvalidDataException("The saved FET teachers array contains a non-object entry.");
            }

            string key = ReadRequiredString(teacher, "key");
            _ = ReadSavedTeacherMetadata(key, teacher);
            if (!teachersByKey.TryAdd(key, teacher))
            {
                throw new InvalidDataException($"The saved FET teachers array contains duplicate key '{key}'.");
            }
        }

        return teachersByKey;
    }

    private static Dictionary<string, SavedTeacherMetadata> ReadTeacherMetadataMap(JsonObject metadataByKey)
    {
        var metadata = new Dictionary<string, SavedTeacherMetadata>(StringComparer.Ordinal);
        foreach ((string key, JsonNode? node) in metadataByKey)
        {
            if (node is not JsonObject teacherMetadata)
            {
                throw new InvalidDataException($"Saved FET teacher metadata for '{key}' is not an object.");
            }

            metadata.Add(key, ReadSavedTeacherMetadata(key, teacherMetadata));
        }

        return metadata;
    }

    private static SavedTeacherMetadata ReadSavedTeacherMetadata(string key, JsonObject metadata)
    {
        if (!string.Equals(ReadRequiredString(metadata, "key"), key, StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Saved FET teacher metadata key '{key}' does not match its entry.");
        }

        if (!string.Equals(ReadRequiredString(metadata, "name"), key, StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Saved FET teacher name key '{key}' does not match its entry.");
        }

        _ = ReadRequiredString(metadata, "displayName");
        _ = GetOptionalString(metadata, "teacherName");
        string sourceName = GetOptionalString(metadata, "sourceName") ?? string.Empty;
        if (sourceName.Length == 0)
        {
            sourceName = GetOptionalString(metadata, "sourceDisplayName") ?? string.Empty;
        }

        if (sourceName.Length == 0)
        {
            throw new InvalidDataException($"Saved FET teacher '{key}' has an empty source name.");
        }

        string matchStatus = ReadRequiredString(metadata, "matchStatus");
        int? teacherId = ReadNullableTeacherId(metadata);
        int[] candidateTeacherIds = ReadPositiveIntegerArray(metadata, "candidateTeacherIds");
        return new SavedTeacherMetadata(sourceName, matchStatus, teacherId, candidateTeacherIds);
    }

    private static int? ReadNullableTeacherId(JsonObject metadata)
    {
        if (!metadata.TryGetPropertyValue("teacherId", out JsonNode? node))
        {
            throw new InvalidDataException("Saved FET teacher metadata is missing teacherId.");
        }

        if (node is null)
        {
            return null;
        }

        if (node is JsonValue value && value.TryGetValue(out int teacherId) && teacherId > 0)
        {
            return teacherId;
        }

        throw new InvalidDataException("Saved FET teacher metadata has an invalid teacherId.");
    }

    private static int[] ReadPositiveIntegerArray(JsonObject parent, string propertyName)
    {
        if (parent[propertyName] is not JsonArray array)
        {
            throw new InvalidDataException($"Saved FET field '{propertyName}' is not an array.");
        }

        var values = new List<int>(array.Count);
        var distinct = new HashSet<int>();
        foreach (JsonNode? node in array)
        {
            if (node is not JsonValue value
                || !value.TryGetValue(out int teacherId)
                || teacherId <= 0
                || !distinct.Add(teacherId))
            {
                throw new InvalidDataException($"Saved FET field '{propertyName}' contains an invalid id.");
            }

            values.Add(teacherId);
        }

        return values.ToArray();
    }

    private static List<string> ReadUniqueStringArray(JsonArray array, string propertyName)
    {
        var values = new List<string>(array.Count);
        var distinct = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonNode? node in array)
        {
            string value = ReadRequiredStringNode(node, propertyName);
            if (!distinct.Add(value))
            {
                throw new InvalidDataException($"Saved FET field '{propertyName}' contains duplicate '{value}'.");
            }

            values.Add(value);
        }

        return values;
    }

    private static string ReadRequiredStringNode(JsonNode? node, string propertyName)
    {
        if (node is JsonValue value && value.TryGetValue(out string? text) && !string.IsNullOrWhiteSpace(text))
        {
            return text.Trim();
        }

        throw new InvalidDataException($"Saved FET field '{propertyName}' contains an empty or non-string value.");
    }

    private static void EnsureTeacherEntriesMatch(
        Dictionary<string, SavedTeacherMetadata> metadata,
        Dictionary<string, JsonObject> teachers)
    {
        if (metadata.Count != teachers.Count || metadata.Keys.Any(key => !teachers.ContainsKey(key)))
        {
            throw new InvalidDataException("Saved FET teacher metadata does not match the teachers array.");
        }

        foreach ((string key, SavedTeacherMetadata storedMetadata) in metadata)
        {
            SavedTeacherMetadata arrayMetadata = ReadSavedTeacherMetadata(key, teachers[key]);
            if (!AreMetadataEquivalent(storedMetadata, arrayMetadata))
            {
                throw new InvalidDataException($"Saved FET teacher metadata for '{key}' is inconsistent.");
            }
        }
    }

    private static bool AreMetadataEquivalent(
        SavedTeacherMetadata first,
        SavedTeacherMetadata second) =>
        string.Equals(first.SourceName, second.SourceName, StringComparison.Ordinal)
        && string.Equals(first.MatchStatus, second.MatchStatus, StringComparison.Ordinal)
        && first.TeacherId == second.TeacherId
        && first.CandidateTeacherIds.SequenceEqual(second.CandidateTeacherIds);

    private static void ValidateUnresolvedTeacherKeys(
        JsonObject root,
        IReadOnlyList<string> unresolvedKeys,
        Dictionary<string, SavedTeacherMetadata> metadata,
        Dictionary<string, JsonObject> teachers)
    {
        foreach (string key in unresolvedKeys)
        {
            if (!metadata.TryGetValue(key, out SavedTeacherMetadata? entry)
                || !teachers.ContainsKey(key)
                || entry.TeacherId is not null)
            {
                throw new InvalidDataException($"Saved FET unresolved teacher '{key}' has inconsistent metadata.");
            }

            _ = RequireObjectEntry(root, "timetables", key);
        }
    }

    private static JsonObject RequireObjectProperty(JsonObject parent, string propertyName)
    {
        if (parent[propertyName] is JsonObject property)
        {
            return property;
        }

        throw new InvalidDataException($"Saved FET field '{propertyName}' is not an object.");
    }

    private static JsonArray RequireArrayProperty(JsonObject parent, string propertyName)
    {
        if (parent[propertyName] is JsonArray property)
        {
            return property;
        }

        throw new InvalidDataException($"Saved FET field '{propertyName}' is not an array.");
    }

    private static JsonObject RequireObjectEntry(JsonObject parent, string propertyName, string key)
    {
        JsonObject container = RequireObjectProperty(parent, propertyName);
        return RequireObjectEntry(container, key);
    }

    private static JsonObject RequireObjectEntry(JsonObject container, string key)
    {
        if (container[key] is JsonObject entry)
        {
            return entry;
        }

        throw new InvalidDataException($"Saved FET object has no entry for '{key}'.");
    }

    private static string ReadRequiredString(JsonObject parent, string propertyName)
    {
        string? value = GetOptionalString(parent, propertyName);
        return string.IsNullOrWhiteSpace(value)
            ? throw new InvalidDataException($"Saved FET field '{propertyName}' is missing or invalid.")
            : value;
    }

    private static string? GetOptionalString(JsonObject parent, string propertyName)
    {
        if (!parent.TryGetPropertyValue(propertyName, out JsonNode? node) || node is null)
        {
            return null;
        }

        if (node is JsonValue value && value.TryGetValue(out string? text))
        {
            return text?.Trim();
        }

        throw new InvalidDataException($"Saved FET field '{propertyName}' is not a string.");
    }

    private static SlotContext ReadSlotContext(JsonObject root, string key)
    {
        var context = new SlotContextBuilder();
        JsonObject timetable = RequireObjectEntry(root, "timetables", key);
        ReadDays(timetable, context);
        return context.Build();
    }

    private static void ReadDays(JsonObject days, SlotContextBuilder context)
    {
        foreach ((string _, JsonNode? dayNode) in days)
        {
            if (dayNode is not JsonObject day)
            {
                throw new InvalidDataException("A saved FET timetable day is not an object.");
            }

            ReadPeriods(day, context);
        }
    }

    private static void ReadPeriods(JsonObject periods, SlotContextBuilder context)
    {
        foreach ((string _, JsonNode? periodNode) in periods)
        {
            if (periodNode is not JsonObject period)
            {
                throw new InvalidDataException("A saved FET timetable period is not an object.");
            }

            ReadSlots(period, context);
        }
    }

    private static void ReadSlots(JsonObject slots, SlotContextBuilder context)
    {
        foreach ((string _, JsonNode? slotNode) in slots)
        {
            if (slotNode is not JsonObject slot)
            {
                throw new InvalidDataException("A saved FET timetable slot is not an object.");
            }

            context.AddSlot(slot);
        }
    }

    private static void PatchTeacherMetadata(JsonObject metadata, PendingTeacherMapping mapping)
    {
        string key = mapping.Key;
        string sourceName = mapping.SourceName;
        Teacher teacher = mapping.Teacher;
        metadata["key"] = key;
        metadata["name"] = key;
        metadata["displayName"] = teacher.FullName;
        metadata["sourceName"] = sourceName;
        metadata["sourceDisplayName"] = sourceName.Replace('_', ' ');
        metadata["teacherId"] = teacher.Id;
        metadata["teacherName"] = teacher.FullName;
        metadata["matchStatus"] = "manual";
        metadata["candidateTeacherIds"] = new JsonArray(JsonValue.Create(teacher.Id));
    }

    private static void PatchTeacherArray(SavedFetDocument document, PendingTeacherMapping mapping)
    {
        if (!document.TeachersByKey.TryGetValue(mapping.Key, out JsonObject? teacherMetadata))
        {
            throw new InvalidDataException($"The saved FET teachers array has no entry for '{mapping.Key}'.");
        }

        PatchTeacherMetadata(teacherMetadata, mapping);
    }

    private static void RemoveUnresolvedKey(SavedFetDocument document, string key)
    {
        for (int index = 0; index < document.UnresolvedKeys.Count; index++)
        {
            if (ReadRequiredStringNode(document.UnresolvedKeys[index], "unresolvedTeacherKeys") == key)
            {
                document.UnresolvedKeys.RemoveAt(index);
                document.UnresolvedKeySet.Remove(key);
                return;
            }
        }

        throw new InvalidDataException($"The saved FET unresolved-teacher array has no entry for '{key}'.");
    }

    private static JsonObject ParseObject(string json)
    {
        try
        {
            return JsonNode.Parse(json) as JsonObject
                ?? throw new InvalidDataException("The saved FET timetable root is not an object.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("The saved FET timetable document is invalid.", ex);
        }
    }

    private sealed class SlotContextBuilder
    {
        private readonly SortedSet<string> _subjects = new(StringComparer.Ordinal);
        private readonly SortedSet<string> _classes = new(StringComparer.Ordinal);

        public void AddSlot(JsonObject slot)
        {
            string subject = GetOptionalString(slot, "subject") ?? string.Empty;
            if (subject.Length > 0)
            {
                _subjects.Add(subject);
            }

            string students = GetOptionalString(slot, "students") ?? string.Empty;
            foreach (string group in students.Split(
                ['+', ','],
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                string className = SubgroupSuffix.Replace(group, string.Empty).Trim();
                if (className.Length > 0)
                {
                    _classes.Add(className);
                }
            }
        }

        public SlotContext Build() => new(_subjects.ToArray(), _classes.ToArray());
    }

    private static List<PendingTeacherMapping> BuildPendingMappings(
        IReadOnlyList<(string Key, int TeacherId)> mappings,
        SavedFetDocument document,
        TeacherDirectory directory,
        string schoolYear,
        bool isCorrection = false)
    {
        var pending = new List<PendingTeacherMapping>(mappings.Count);
        foreach ((string key, int teacherId) in mappings)
        {
            pending.Add(CreatePendingMapping((key, teacherId), document, directory, schoolYear, isCorrection));
        }

        return pending;
    }

    private static PendingTeacherMapping CreatePendingMapping(
        (string Key, int TeacherId) mapping,
        SavedFetDocument document,
        TeacherDirectory directory,
        string schoolYear,
        bool isCorrection)
    {
        string key = mapping.Key.Trim();
        SavedTeacherMetadata metadata = isCorrection
            ? GetMetadata(key, document)
            : GetUnresolvedMetadata(key, document);
        Teacher teacher = GetTeacherForSchoolYear(mapping.TeacherId, schoolYear, directory);

        string normalizedAlias = TeacherNameKey.NormalizeIdentityKey(metadata.SourceName);
        TeacherAlias? existingAlias = directory.Aliases.FirstOrDefault(alias =>
            string.Equals(alias.SchoolYear, schoolYear, StringComparison.Ordinal)
            && string.Equals(
                TeacherNameKey.NormalizeIdentityKey(alias.AliasName),
                normalizedAlias,
                StringComparison.Ordinal));

        int? oldTeacherId = existingAlias?.TeacherId ?? metadata.TeacherId;
        int? existingAliasId = existingAlias?.Id;

        var pending = new PendingTeacherMapping(key, metadata.SourceName, teacher, oldTeacherId, existingAliasId,
            existingAlias is null ? null : new TeacherAlias { Id = existingAlias.Id, TeacherId = existingAlias.TeacherId, AliasName = existingAlias.AliasName, AliasNormalized = existingAlias.AliasNormalized, Source = existingAlias.Source, SchoolYear = existingAlias.SchoolYear, NormalizerVersion = existingAlias.NormalizerVersion, CreatedAt = existingAlias.CreatedAt, UpdatedAt = existingAlias.UpdatedAt, DeletedAt = existingAlias.DeletedAt },
            metadata.TeacherId);
        EnsureAliasAvailable(pending, schoolYear, directory, isCorrection);
        return pending;
    }

    private static SavedTeacherMetadata GetMetadata(string key, SavedFetDocument document)
    {
        if (document.MetadataByKey.TryGetValue(key, out SavedTeacherMetadata? metadata))
        {
            return metadata;
        }

        throw new InvalidOperationException($"FET teacher '{key}' is not found in the timetable document.");
    }

    private static SavedTeacherMetadata GetUnresolvedMetadata(string key, SavedFetDocument document)
    {
        if (document.UnresolvedKeySet.Contains(key)
            && document.MetadataByKey.TryGetValue(key, out SavedTeacherMetadata? metadata))
        {
            return metadata;
        }

        throw new InvalidOperationException($"FET teacher '{key}' is no longer unresolved.");
    }

    private static Teacher GetTeacherForSchoolYear(
        int teacherId,
        string schoolYear,
        TeacherDirectory directory)
    {
        if (directory.ById.TryGetValue(teacherId, out Teacher? teacher)
            && string.Equals(teacher.SchoolYear, schoolYear, StringComparison.Ordinal))
        {
            return teacher;
        }

        throw new InvalidOperationException($"Teacher {teacherId} does not belong to school year {schoolYear}.");
    }

    private static void EnsureAliasAvailable(
        PendingTeacherMapping mapping,
        string schoolYear,
        TeacherDirectory directory,
        bool isCorrection)
    {
        string normalizedAlias = TeacherNameKey.NormalizeIdentityKey(mapping.SourceName);
        if (normalizedAlias.Length == 0)
        {
            throw new InvalidDataException($"FET teacher '{mapping.Key}' has an empty alias.");
        }

        TeacherAlias? conflict = directory.Aliases.FirstOrDefault(alias =>
            alias.TeacherId != mapping.Teacher.Id
            && string.Equals(alias.SchoolYear, schoolYear, StringComparison.Ordinal)
            && string.Equals(
                TeacherNameKey.NormalizeIdentityKey(alias.AliasName),
                normalizedAlias,
                StringComparison.Ordinal));
        if (conflict is null)
        {
            return;
        }

        if (isCorrection && mapping.OldTeacherId.HasValue && conflict.TeacherId == mapping.OldTeacherId.Value)
        {
            // Intentional retargeting of the existing alias from old teacher to new teacher
            return;
        }

        Teacher? owner = directory.ById.GetValueOrDefault(conflict.TeacherId);
        throw new FetTeacherMappingConflictException(
            mapping.SourceName,
            owner?.FullName ?? conflict.AliasName);
    }

    private async Task ApplyMappingsAsync(
        IReadOnlyList<PendingTeacherMapping> mappings,
        SavedFetDocument document,
        MappingDestination destination,
        CancellationToken ct)
    {
        foreach (PendingTeacherMapping mapping in mappings)
        {
            if (mapping.OldTeacherId.HasValue && mapping.OldTeacherId.Value != mapping.Teacher.Id)
            {
                await _teacherStore.RetargetAliasAsync(
                    mapping.OldTeacherId.Value,
                    mapping.Teacher.Id,
                    destination.SchoolYear,
                    mapping.SourceName,
                    ManualAliasSource,
                    ct).ConfigureAwait(false);
            }
            else
            {
                await _teacherStore.UpsertAliasAsync(
                    mapping.Teacher.Id,
                    destination.SchoolYear,
                    mapping.SourceName,
                    ManualAliasSource,
                    ct).ConfigureAwait(false);
            }

            PatchTeacherMetadata(RequireObjectEntry(
                document.TeacherMetadataByKey,
                mapping.Key), mapping);
            PatchTeacherArray(document, mapping);
            if (document.UnresolvedKeySet.Contains(mapping.Key))
            {
                RemoveUnresolvedKey(document, mapping.Key);
            }
        }
    }

    private async Task SaveDocumentAndAuditAsync(
        SavedFetDocument document,
        int mappingCount,
        MappingDestination destination,
        CancellationToken ct)
    {
        await _timetableStore.UpsertAsync(
            destination.SchoolYear,
            destination.CycleCode,
            document.Root.ToJsonString(JsonOptions),
            expectedRevision: document.Revision,
            expectedGenerationId: document.GenerationId,
            policyJson: document.PolicyJson,
            ct: ct).ConfigureAwait(false);
        await _auditSink.RecordFetTeacherMappingsSavedAsync(
            mappingCount,
            destination.SchoolYear,
            destination.CycleCode,
            destination.ActorUserId,
            ct).ConfigureAwait(false);
    }
}
