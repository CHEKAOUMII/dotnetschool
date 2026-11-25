using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.Staff;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;

namespace Pencil2.Application.ImportCenter.Fet;

public sealed record FetSectionOption(
    string SectionCode,
    string DisplayName,
    string? LevelCode = null,
    string? StreamCode = null);

public sealed record FetSectionItem(
    string SourceName,
    string? SectionCode,
    string MatchStatus,
    string? SuggestedCode,
    IReadOnlyList<string> CandidateSectionCodes,
    int LessonCount,
    int TeacherCount,
    IReadOnlyList<string> TeacherNames,
    IReadOnlyList<string> Subgroups,
    string? StaleSectionCode = null);

public sealed record FetSectionMappingReport(
    IReadOnlyList<FetSectionItem> Items,
    IReadOnlyList<FetSectionOption> CanonicalSections,
    FetSectionReview? Review = null);

public sealed record FetSectionReview(
    string SchoolYear, string CycleCode, long ActorUserId, int Revision, string GenerationId,
    CorrectionSessionStamp? SessionStamp);

/// <summary>
/// Reviews unresolved FET sections and persists confirmed mappings scoped by school year and cycle.
/// Updates the timetable document activities and section metadata without renaming canonical sections.
/// </summary>
public sealed class FetSectionMappingService
{
    private readonly ISectionStore _sectionStore;
    private readonly IFetSectionMappingStore _mappingStore;
    private readonly ITimetableDataStore _timetableStore;
    private readonly ISchoolYearProvider _schoolYearProvider;
    private readonly IActorProvider _actorProvider;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IImportLifecycleAuditSink _auditSink;
    private readonly IAcademicWriteGuard _guard;
    private readonly IFetMappingCorrectionPlanScope _planScope;

    private sealed record MappingDestination(
        string SchoolYear, string CycleCode, long ActorUserId, CorrectionSessionStamp? SessionStamp);

    public FetSectionMappingService(
        ISectionStore sectionStore,
        ITimetableDataStore timetableStore,
        ISchoolYearProvider schoolYearProvider,
        IActorProvider actorProvider,
        IUnitOfWork unitOfWork,
        IImportLifecycleAuditSink auditSink,
        IFetSectionMappingStore mappingStore,
        IAcademicWriteGuard guard,
        IFetMappingCorrectionPlanScope? planScope = null)
    {
        ArgumentNullException.ThrowIfNull(sectionStore);
        ArgumentNullException.ThrowIfNull(timetableStore);
        ArgumentNullException.ThrowIfNull(schoolYearProvider);
        ArgumentNullException.ThrowIfNull(actorProvider);
        ArgumentNullException.ThrowIfNull(unitOfWork);
        ArgumentNullException.ThrowIfNull(auditSink);
        ArgumentNullException.ThrowIfNull(mappingStore);
        ArgumentNullException.ThrowIfNull(guard);

        _sectionStore = sectionStore;
        _timetableStore = timetableStore;
        _schoolYearProvider = schoolYearProvider;
        _actorProvider = actorProvider;
        _unitOfWork = unitOfWork;
        _auditSink = auditSink;
        _mappingStore = mappingStore;
        _guard = guard;
        _planScope = planScope ?? NullFetMappingCorrectionPlanScope.Instance;
    }

    /// <summary>
    /// Loads all FET sections present in the active timetable document, categorized with
    /// lesson/teacher counts, current resolution status, and active canonical section options.
    /// </summary>
    public async Task<FetSectionMappingReport> GetAllAsync(CancellationToken ct = default)
    {
        MappingDestination? destination = await GetReadableDestinationAsync(ct).ConfigureAwait(false);
        if (destination is null)
        {
            return new FetSectionMappingReport([], []);
        }

        return await ReadReportAsync(destination, ct).ConfigureAwait(false);
    }

    private async Task<FetSectionMappingReport> ReadReportAsync(
        MappingDestination destination,
        CancellationToken ct)
    {
        TimetableDataRow? timetable = await _timetableStore
            .GetAsync(destination.SchoolYear, destination.CycleCode, ct)
            .ConfigureAwait(false);

        if (timetable is null || string.IsNullOrWhiteSpace(timetable.DataJson))
        {
            return new FetSectionMappingReport([], []);
        }

        if (!TimetableDocumentCodec.TryDecode(timetable.DataJson, out TimetableDocument? document, out _) || document is null)
        {
            throw new InvalidOperationException("The saved timetable JSON could not be parsed.");
        }

        IReadOnlyList<Section> sections = await _sectionStore
            .ListActiveByYearAndCycleAsync(destination.SchoolYear, destination.CycleCode, ct)
            .ConfigureAwait(false);

        IReadOnlyList<SectionAlias> aliases = await _sectionStore
            .ListAliasesByCycleAsync(destination.CycleCode, ct)
            .ConfigureAwait(false);

        IReadOnlyList<FetSectionMapping> confirmedMappings =
            await _mappingStore.ListByYearAndCycleAsync(destination.SchoolYear, destination.CycleCode, ct).ConfigureAwait(false);

        var canonicalOptions = sections
            .Select(s => new FetSectionOption(
                s.SectionCode,
                string.IsNullOrWhiteSpace(s.RawName) ? s.SectionCode : s.RawName,
                s.LevelCode,
                s.StreamCode))
            .OrderBy(o => o.SectionCode, StringComparer.Ordinal)
            .ToList();

        List<FetSectionItem> items = ExtractSectionItems(document, sections, aliases, confirmedMappings);

        MappingDestination? current = await GetReadableDestinationAsync(ct).ConfigureAwait(false);
        if (current != destination)
        {
            throw new InvalidOperationException("The FET mapping destination changed during review.");
        }

        return new FetSectionMappingReport(items, canonicalOptions,
            new FetSectionReview(destination.SchoolYear, destination.CycleCode, destination.ActorUserId,
                timetable.Revision, timetable.GenerationId, destination.SessionStamp));
    }

    /// <summary>
    /// Saves confirmed section mappings scoped by school year and cycle.
    /// Updates the timetable document and records an audit event.
    /// </summary>
    public async Task SaveAsync(
        IReadOnlyList<(string SourceName, string SectionCode)> mappings,
        FetSectionReview review,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(mappings);
        ArgumentNullException.ThrowIfNull(review);
        if (mappings.Count == 0)
        {
            throw new ArgumentException("At least one section mapping is required.", nameof(mappings));
        }

        var capturedMappings = mappings.ToArray();
        MappingDestination destination = await GetWritableDestinationAsync(ct).ConfigureAwait(false);
        RequireReviewDestination(review, destination);
        IReadOnlyList<Section> activeSections = await _sectionStore
            .ListActiveByYearAndCycleAsync(destination.SchoolYear, destination.CycleCode, ct)
            .ConfigureAwait(false);

        ValidateMappings(capturedMappings, activeSections);

        await _unitOfWork.ExecuteAsync(
            token => SaveMappingsWithinUnitOfWorkAsync(capturedMappings, destination, review, token),
            ct).ConfigureAwait(false);
    }

    public async Task<FetSectionCorrectionRequest> CaptureCorrectionAsync(
        IReadOnlyList<(string SourceName, string SectionCode)> mappings,
        FetSectionReview review,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(mappings);
        ArgumentNullException.ThrowIfNull(review);
        if (mappings.Count == 0)
        {
            throw new ArgumentException("At least one section mapping is required.", nameof(mappings));
        }

        MappingDestination? destination = await GetReadableDestinationAsync(ct).ConfigureAwait(false);
        if (destination is null)
        {
            throw new InvalidOperationException("No active school year is available for FET section mapping.");
        }

        RequireReviewDestination(review, destination);
        var capturedMappings = mappings.ToArray();
        IReadOnlyList<Section> activeSections = await _sectionStore
            .ListActiveByYearAndCycleAsync(destination.SchoolYear, destination.CycleCode, ct)
            .ConfigureAwait(false);

        ValidateMappings(capturedMappings, activeSections);

        TimetableDataRow? timetable = await _timetableStore
            .GetAsync(destination.SchoolYear, destination.CycleCode, ct)
            .ConfigureAwait(false);
        if (timetable is null || string.IsNullOrWhiteSpace(timetable.DataJson))
        {
            throw new InvalidOperationException("The active FET timetable is no longer available.");
        }

        if (timetable.Revision != review.Revision || timetable.GenerationId != review.GenerationId)
        {
            throw new InvalidOperationException("The FET timetable changed since the section mapping review.");
        }

        string dataHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(timetable.DataJson)));

        if (!TimetableDocumentCodec.TryDecode(timetable.DataJson, out TimetableDocument? document, out _) || document is null)
        {
            throw new InvalidOperationException("The saved timetable JSON could not be parsed.");
        }

        IReadOnlyList<FetSectionMapping> existingMappings = await _mappingStore
            .ListByYearAndCycleAsync(destination.SchoolYear, destination.CycleCode, ct)
            .ConfigureAwait(false);
        var existingMap = existingMappings.ToDictionary(m => m.SourceName, StringComparer.Ordinal);

        IReadOnlyList<FetSectionMappingEntry> entries = Array.AsReadOnly(capturedMappings.Select(m =>
        {
            string source = m.SourceName.Trim();
            string code = m.SectionCode.Trim().ToUpperInvariant();
            string? prevCode = document.SectionMetaBySource.TryGetValue(source, out var sm) ? sm.SectionCode : null;
            existingMap.TryGetValue(source, out FetSectionMapping? row);
            return new FetSectionMappingEntry(source, code, prevCode, row?.Id, row?.SectionCode, row?.SchoolYear, row?.CycleCode,
                row?.CreatedAt, row?.UpdatedAt, row?.DeletedAt);
        }).ToArray());

        return new FetSectionCorrectionRequest(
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
        FetSectionCorrectionRequest request,
        FetSectionReview review,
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

        CorrectionOperation operation = FetMappingCorrection.ForSection(request, review.CycleCode);
        if (!correction.Matches(operation) || correction.Reason != request.Reason)
        {
            throw new InvalidOperationException("The correction confirmation does not match the section mapping request.");
        }

        MappingDestination destination = await GetWritableDestinationAsync(ct, FetMappingCorrection.SectionOperation)
            .ConfigureAwait(false);
        RequireReviewDestination(review, destination);

        if (request.SchoolYear != destination.SchoolYear || request.CycleCode != destination.CycleCode)
        {
            throw new InvalidOperationException("The correction request destination does not match the active destination.");
        }

        await _unitOfWork.ExecuteAsync(
            token => CorrectSectionMappingsWithinUnitOfWorkAsync(request, destination, review, correction, token),
            ct).ConfigureAwait(false);
    }

    private async Task<MappingDestination?> GetReadableDestinationAsync(CancellationToken ct)
    {
        ActorContext actor = _actorProvider.Current;
        AccessPolicy.Require(actor, Capability.PageView("settings-imports"));
        string cycle = AccessPolicy.RequireCycle(actor);
        string? activeYear = await _schoolYearProvider.GetActiveAsync(ct).ConfigureAwait(false);
        string year = activeYear?.Trim() ?? string.Empty;
        return year.Length == 0 ? null : new MappingDestination(year, cycle, actor.UserId,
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
            throw new InvalidOperationException("No active school year is available for FET section mapping.");
        }

        _guard.Require(new AcademicWriteIntent(Capability.ImportWrite, year, Operation: operation));

        return new MappingDestination(year, cycle, actor.UserId,
            (_actorProvider as ICorrectionSession)?.CorrectionStamp);
    }

    private static void RequireReviewDestination(FetSectionReview review, MappingDestination destination)
    {
        if (review.SchoolYear != destination.SchoolYear || review.CycleCode != destination.CycleCode
            || review.ActorUserId != destination.ActorUserId || review.SessionStamp != destination.SessionStamp)
        {
            throw new InvalidOperationException("The FET mapping review no longer matches the destination.");
        }
    }

    private static void ValidateMappings(
        IReadOnlyList<(string SourceName, string SectionCode)> mappings,
        IReadOnlyList<Section> activeSections)
    {
        var validCodes = activeSections
            .Select(s => s.SectionCode)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var sources = new HashSet<string>(StringComparer.Ordinal);
        foreach ((string source, string code) in mappings)
        {
            string normalizedSource = source?.Trim() ?? string.Empty;
            string normalizedCode = code?.Trim().ToUpperInvariant() ?? string.Empty;

            if (normalizedSource.Length == 0 || normalizedCode.Length == 0 || !sources.Add(normalizedSource))
            {
                throw new ArgumentException("Mappings must contain non-empty unique source names and valid section codes.", nameof(mappings));
            }

            if (!validCodes.Contains(normalizedCode))
            {
                throw new ArgumentException($"Section code '{code}' is not an active canonical section for the target school year and cycle.", nameof(mappings));
            }
        }
    }

    private async Task SaveMappingsWithinUnitOfWorkAsync(
        (string SourceName, string SectionCode)[] mappings,
        MappingDestination destination,
        FetSectionReview review,
        CancellationToken ct)
    {
        // Revalidate the actor/destination inside the transaction: the caller checked
        // before entering, but the write must not land on a destination that changed
        // underneath us (session switch, logout, cycle or year change).
        MappingDestination confirmed = await GetWritableDestinationAsync(ct).ConfigureAwait(false);
        if (confirmed != destination)
        {
            throw new InvalidOperationException(
                "The write destination changed during the mapping operation; nothing was saved.");
        }

        // Re-read the eligible canonical sections inside the transaction and reject any
        // target that is not an active section of the captured year and cycle. The
        // mappings table is reference data for the captured destination, so a stale,
        // deleted, foreign-year or foreign-cycle target must fail the whole operation.
        IReadOnlyList<Section> activeSections = await _sectionStore
            .ListActiveByYearAndCycleAsync(destination.SchoolYear, destination.CycleCode, ct)
            .ConfigureAwait(false);
        ValidateMappings(mappings, activeSections);

        TimetableDataRow? timetable = await _timetableStore
            .GetAsync(destination.SchoolYear, destination.CycleCode, ct)
            .ConfigureAwait(false);

        if (timetable is null || string.IsNullOrWhiteSpace(timetable.DataJson))
        {
            throw new InvalidOperationException("The active FET timetable is no longer available.");
        }

        if (!TimetableDocumentCodec.TryDecode(timetable.DataJson, out TimetableDocument? document, out _) || document is null)
        {
            throw new InvalidOperationException("The saved timetable JSON could not be parsed.");
        }

        if (timetable.Revision != review.Revision || timetable.GenerationId != review.GenerationId)
        {
            throw new InvalidOperationException("The FET timetable changed since the mapping review.");
        }

        var sourceNames = document.Activities.SelectMany(activity => activity.StudentGroups)
            .Select(ExtractSourceClassName)
            .Concat(document.SectionMetaBySource.Keys.Select(FetSectionNames.ExtractBaseClassName))
            .ToHashSet(StringComparer.Ordinal);
        if (mappings.Any(mapping => !sourceNames.Contains(mapping.SourceName.Trim())))
        {
            throw new InvalidOperationException("A reviewed FET source no longer exists in the timetable.");
        }

        foreach ((string source, string code) in mappings)
        {
            await _mappingStore.UpsertAsync(
                destination.SchoolYear, destination.CycleCode, source.Trim(),
                code.Trim().ToUpperInvariant(), ct).ConfigureAwait(false);
        }

        var mappingDict = mappings.ToDictionary(
            m => m.SourceName.Trim(),
            m => m.SectionCode.Trim().ToUpperInvariant(),
            StringComparer.Ordinal);

        ApplySectionMappingsToDocument(document, mappingDict, activeSections);

        // 7. Save document with concurrency checks
        string updatedJson = TimetableDocumentCodec.Encode(document);
        await _timetableStore.UpsertAsync(
            destination.SchoolYear,
            destination.CycleCode,
            updatedJson,
            expectedRevision: timetable.Revision,
            expectedGenerationId: timetable.GenerationId,
            policyJson: timetable.PolicyJson,
            ct: ct).ConfigureAwait(false);

        // 8. Record audit event
        await _auditSink.RecordFetSectionMappingsSavedAsync(
            mappings.Length,
            destination.SchoolYear,
            destination.CycleCode,
            destination.ActorUserId,
            ct).ConfigureAwait(false);

        RequireReviewDestination(review, await GetWritableDestinationAsync(ct).ConfigureAwait(false));
    }

    private async Task CorrectSectionMappingsWithinUnitOfWorkAsync(
        FetSectionCorrectionRequest request,
        MappingDestination destination,
        FetSectionReview review,
        ConfirmedCorrection correction,
        CancellationToken ct)
    {
        correction.RequireValid();
        MappingDestination confirmed = await GetWritableDestinationAsync(ct, FetMappingCorrection.SectionOperation)
            .ConfigureAwait(false);
        if (confirmed != destination)
        {
            throw new InvalidOperationException(
                "The write destination changed during the mapping operation; nothing was saved.");
        }

        IReadOnlyList<Section> activeSections = await _sectionStore
            .ListActiveByYearAndCycleAsync(destination.SchoolYear, destination.CycleCode, ct)
            .ConfigureAwait(false);
        var mappings = request.Mappings.Select(m => (m.SourceName, m.SectionCode)).ToArray();
        ValidateMappings(mappings, activeSections);

        TimetableDataRow? timetable = await _timetableStore
            .GetAsync(destination.SchoolYear, destination.CycleCode, ct)
            .ConfigureAwait(false);

        if (timetable is null || string.IsNullOrWhiteSpace(timetable.DataJson))
        {
            throw new InvalidOperationException("The active FET timetable is no longer available.");
        }

        if (!TimetableDocumentCodec.TryDecode(timetable.DataJson, out TimetableDocument? document, out _) || document is null)
        {
            throw new InvalidOperationException("The saved timetable JSON could not be parsed.");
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

        var sourceNames = document.Activities.SelectMany(activity => activity.StudentGroups)
            .Select(ExtractSourceClassName)
            .Concat(document.SectionMetaBySource.Keys.Select(FetSectionNames.ExtractBaseClassName))
            .ToHashSet(StringComparer.Ordinal);
        if (mappings.Any(mapping => !sourceNames.Contains(mapping.SourceName.Trim())))
        {
            throw new InvalidOperationException("A reviewed FET source no longer exists in the timetable.");
        }

        var mappingDict = mappings.ToDictionary(
            m => m.SourceName.Trim(),
            m => m.SectionCode.Trim().ToUpperInvariant(),
            StringComparer.Ordinal);

        // Derive expected new document and expectedDataJson deterministically
        if (!TimetableDocumentCodec.TryDecode(timetable.DataJson, out TimetableDocument? expectedDoc, out _) || expectedDoc is null)
        {
            throw new InvalidOperationException("The saved timetable JSON could not be parsed.");
        }
        ApplySectionMappingsToDocument(expectedDoc, mappingDict, activeSections);
        string expectedDataJson = TimetableDocumentCodec.Encode(expectedDoc);
        string expectedNewHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(expectedDataJson)));

        string beforeJson = System.Text.Json.JsonSerializer.Serialize(new
        {
            revision = timetable.Revision,
            generationId = timetable.GenerationId,
            timetableHash = currentHash,
            mappings = request.Mappings.Select(m => new
            {
                sourceName = m.SourceName,
                previousSectionCode = m.PreviousSectionCode ?? (document.SectionMetaBySource.TryGetValue(m.SourceName, out var sm) ? sm.SectionCode : null),
                previousMatchStatus = document.SectionMetaBySource.TryGetValue(m.SourceName, out var sm2) ? sm2.MatchStatus : null,
            }).ToArray(),
        });

        string afterJson = System.Text.Json.JsonSerializer.Serialize(new
        {
            revision = timetable.Revision + 1,
            generationId = timetable.GenerationId,
            timetableHash = expectedNewHash,
            mappings = request.Mappings.Select(m => new
            {
                sourceName = m.SourceName,
                sectionCode = m.SectionCode,
            }).ToArray(),
        });

        IReadOnlyList<FetSectionMapping> existingMappings = await _mappingStore
            .ListByYearAndCycleAsync(destination.SchoolYear, destination.CycleCode, ct)
            .ConfigureAwait(false);
        var existingMap = existingMappings.ToDictionary(m => m.SourceName, StringComparer.Ordinal);

        foreach (FetSectionMappingEntry entry in request.Mappings)
        {
            string source = entry.SourceName.Trim();
            string frozenCode = entry.SectionCode.Trim().ToUpperInvariant();
            existingMap.TryGetValue(source, out FetSectionMapping? persisted);
            if (persisted is null)
            {
                if (entry.ExistingMappingId.HasValue || entry.ExistingSectionCode is not null
                    || entry.ExistingSchoolYear is not null || entry.ExistingCycleCode is not null
                    || entry.ExistingMappingCreatedAt.HasValue || entry.ExistingMappingUpdatedAt.HasValue
                    || entry.ExistingMappingDeletedAt.HasValue)
                {
                    throw new InvalidOperationException("The correction request does not match the persisted FET state.");
                }
            }
            else if (entry.ExistingMappingId != persisted.Id
                || entry.ExistingSectionCode != persisted.SectionCode
                || entry.ExistingSchoolYear != persisted.SchoolYear
                || entry.ExistingCycleCode != persisted.CycleCode
                || entry.ExistingMappingCreatedAt != persisted.CreatedAt
                || entry.ExistingMappingUpdatedAt != persisted.UpdatedAt
                || entry.ExistingMappingDeletedAt != persisted.DeletedAt)
            {
                throw new InvalidOperationException("The correction request does not match the persisted FET state.");
            }

            string? documentPrevious = document.SectionMetaBySource.TryGetValue(source, out TimetableSectionMeta? meta) ? meta.SectionCode : null;
            if (entry.PreviousSectionCode != documentPrevious)
            {
                throw new InvalidOperationException("The correction request does not match the persisted FET state.");
            }
        }

        var frozenMappings = request.Mappings.ToDictionary(m => m.SourceName.Trim(), StringComparer.Ordinal);
        var planMappings = mappingDict.Select(pair =>
            new FetSectionMappingPlanItem(
                pair.Key,
                pair.Value,
                frozenMappings[pair.Key].PreviousSectionCode,
                frozenMappings[pair.Key].ExistingMappingId,
                frozenMappings[pair.Key].ExistingSectionCode,
                frozenMappings[pair.Key].ExistingSchoolYear,
                frozenMappings[pair.Key].ExistingCycleCode,
                frozenMappings[pair.Key].ExistingMappingCreatedAt,
                frozenMappings[pair.Key].ExistingMappingUpdatedAt,
                frozenMappings[pair.Key].ExistingMappingDeletedAt
            )).ToList();

        CorrectionOperation operation = FetMappingCorrection.ForSection(request, destination.CycleCode);

        await _planScope.ExecuteAtomicallyAsync(async () =>
        {
        using (_planScope.EnterSectionPlan(
            operation,
            correction.Reason,
            destination.SchoolYear,
            destination.CycleCode,
            destination.ActorUserId,
            timetable.Id,
            timetable.Revision + 1,
            timetable.GenerationId,
            timetable.PolicyJson,
            timetable.DataJson,
            expectedDataJson,
            request.ExpectedTimetableUpdatedAt!.Value,
            planMappings,
            beforeJson,
            afterJson))
        {
            foreach ((string source, string code) in mappings)
            {
                await _mappingStore.UpsertAsync(
                    destination.SchoolYear, destination.CycleCode, source.Trim(),
                    code.Trim().ToUpperInvariant(), ct).ConfigureAwait(false);
            }

            ApplySectionMappingsToDocument(document, mappingDict, activeSections);

            string updatedJson = TimetableDocumentCodec.Encode(document);
            await _timetableStore.UpsertAsync(
                destination.SchoolYear,
                destination.CycleCode,
                updatedJson,
                expectedRevision: timetable.Revision,
                expectedGenerationId: timetable.GenerationId,
                policyJson: timetable.PolicyJson,
                ct: ct).ConfigureAwait(false);

            await _auditSink.RecordFetSectionMappingCorrectionAsync(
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

        RequireReviewDestination(review, await GetWritableDestinationAsync(ct, FetMappingCorrection.SectionOperation).ConfigureAwait(false));
    }

    private static void ApplySectionMappingsToDocument(
        TimetableDocument document,
        Dictionary<string, string> mappingDict,
        IReadOnlyList<Section> activeSections)
    {
        // 3. Update document SectionMetaBySource
        var metaDict = new Dictionary<string, TimetableSectionMeta>(document.SectionMetaBySource, StringComparer.Ordinal);
        foreach ((string source, string code) in mappingDict)
        {
            metaDict[source] = new TimetableSectionMeta
            {
                SourceName = source,
                SectionCode = code,
                MatchStatus = "manual",
                SuggestedCode = null,
                CandidateSectionCodes = [code],
            };
        }

        // Clean up or resolve any stale subgroup entries in SectionMetaBySource
        // (where FetSectionNames.ExtractBaseClassName(src) != src and the base class exists)
        List<string> staleSubgroupKeys = metaDict.Keys
            .Where(src => !string.Equals(FetSectionNames.ExtractBaseClassName(src), src, StringComparison.Ordinal))
            .ToList();

        foreach (string key in staleSubgroupKeys)
        {
            string baseClass = FetSectionNames.ExtractBaseClassName(key);
            if (metaDict.ContainsKey(baseClass))
            {
                metaDict.Remove(key);
            }
            else
            {
                TimetableSectionMeta oldMeta = metaDict[key];
                metaDict.Remove(key);
                metaDict[baseClass] = new TimetableSectionMeta
                {
                    SourceName = baseClass,
                    SectionCode = oldMeta.SectionCode,
                    MatchStatus = oldMeta.MatchStatus,
                    SuggestedCode = oldMeta.SuggestedCode,
                    CandidateSectionCodes = oldMeta.CandidateSectionCodes,
                };
            }
        }

        document.SectionMetaBySource = metaDict;

        // 4. Update activities student groups & classes while preserving OriginalLabel and Subgroup
        var updatedActivities = new List<TimetableActivity>(document.Activities.Count);
        foreach (TimetableActivity activity in document.Activities)
        {
            bool modified = false;
            var updatedGroups = new List<StudentGroupReference>(activity.StudentGroups.Count);

            foreach (StudentGroupReference group in activity.StudentGroups)
            {
                StudentGroupReference reparsed = StudentGroupReference.Parse(group.OriginalLabel ?? group.ClassName);
                string sourceClass = ExtractSourceClassName(group);
                if (mappingDict.TryGetValue(sourceClass, out string? canonicalCode) && !string.IsNullOrWhiteSpace(canonicalCode))
                {
                    string? subgroup = group.Subgroup ?? reparsed.Subgroup;
                    updatedGroups.Add(new StudentGroupReference(canonicalCode, subgroup, group.OriginalLabel));
                    modified = true;
                }
                else
                {
                    updatedGroups.Add(group);
                }
            }

            if (modified)
            {
                updatedActivities.Add(new TimetableActivity(
                    activity.Id,
                    activity.TeacherKey,
                    activity.Subject,
                    activity.StudentsLabel,
                    activity.Room,
                    activity.Span,
                    activity.Teacher,
                    updatedGroups,
                    activity.SourceMetadata,
                    activity.ExtensionData,
                    activity.LegacyLessonExtensionData));
            }
            else
            {
                updatedActivities.Add(activity);
            }
        }
        document.Activities = updatedActivities;

        // 5. Update catalog Classes
        document.Classes = updatedActivities
            .SelectMany(a => a.Classes)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.Ordinal)
            .ToList();

        // 6. Update UnresolvedSectionSources (a target that is no longer an active
        // section of the captured year and cycle counts as unresolved, not as resolved)
        var activeCodeSet = new HashSet<string>(
            activeSections
                .Where(s => s.IsActive && !string.IsNullOrWhiteSpace(s.SectionCode))
                .Select(s => s.SectionCode),
            StringComparer.OrdinalIgnoreCase);
        var unresolved = new List<string>();
        foreach ((string src, TimetableSectionMeta meta) in document.SectionMetaBySource)
        {
            if (string.IsNullOrWhiteSpace(meta.SectionCode)
                || !activeCodeSet.Contains(meta.SectionCode))
            {
                unresolved.Add(src);
            }
        }
        unresolved.Sort(StringComparer.Ordinal);
        document.UnresolvedSectionSources = unresolved;
    }

    private static List<FetSectionItem> ExtractSectionItems(
        TimetableDocument document,
        IReadOnlyList<Section> sections,
        IReadOnlyList<SectionAlias> aliases,
        IReadOnlyList<FetSectionMapping> confirmedMappings)
    {
        var confirmedDict = confirmedMappings.ToDictionary(
            m => m.SourceName,
            m => m.SectionCode,
            StringComparer.Ordinal);

        // Collect stats from activities
        var statsBySource = new Dictionary<string, (int Lessons, HashSet<string> Teachers, HashSet<string> Subgroups)>(StringComparer.Ordinal);

        foreach (TimetableActivity activity in document.Activities)
        {
            string teacherName = activity.Teacher?.TeacherName ?? activity.TeacherKey;

            foreach (StudentGroupReference group in activity.StudentGroups)
            {
                StudentGroupReference reparsed = StudentGroupReference.Parse(group.OriginalLabel ?? group.ClassName);
                string sourceName = !string.IsNullOrWhiteSpace(reparsed.ClassName)
                    ? reparsed.ClassName
                    : ExtractSourceClassName(group);

                if (string.IsNullOrWhiteSpace(sourceName))
                {
                    continue;
                }

                if (!statsBySource.TryGetValue(sourceName, out var stats))
                {
                    stats = (0, new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal));
                    statsBySource[sourceName] = stats;
                }

                stats.Lessons++;
                statsBySource[sourceName] = stats;
                if (!string.IsNullOrWhiteSpace(teacherName))
                {
                    stats.Teachers.Add(teacherName);
                }

                string? subgroup = group.Subgroup ?? reparsed.Subgroup;
                if (!string.IsNullOrWhiteSpace(subgroup))
                {
                    stats.Subgroups.Add(subgroup);
                }
            }
        }

        // Also ensure any keys already in SectionMetaBySource are represented
        foreach (string rawSource in document.SectionMetaBySource.Keys)
        {
            string sourceName = FetSectionNames.ExtractBaseClassName(rawSource);
            if (!string.IsNullOrWhiteSpace(sourceName) && !statsBySource.ContainsKey(sourceName))
            {
                statsBySource[sourceName] = (0, new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal));
            }
        }

        var items = new List<FetSectionItem>(statsBySource.Count);
        var activeCodes = new HashSet<string>(
            sections.Where(s => s.IsActive && !string.IsNullOrWhiteSpace(s.SectionCode))
                .Select(s => s.SectionCode),
            StringComparer.OrdinalIgnoreCase);

        foreach ((string sourceName, var stats) in statsBySource)
        {
            // Check existing metadata
            if (!document.SectionMetaBySource.TryGetValue(sourceName, out TimetableSectionMeta? meta))
            {
                meta = document.SectionMetaBySource
                    .Where(kvp => string.Equals(FetSectionNames.ExtractBaseClassName(kvp.Key), sourceName, StringComparison.Ordinal))
                    .Select(kvp => kvp.Value)
                    .FirstOrDefault();
            }

            FetSectionResolution resolution = FetSectionResolver.Resolve(
                sourceName,
                sections,
                aliases,
                confirmedMappings);

            string? sectionCode;
            string matchStatus;
            string? suggestedCode = resolution.SuggestedCode;
            IReadOnlyList<string> candidates = resolution.CandidateSectionCodes;
            string? staleTarget = null;

            if (meta is not null && !string.IsNullOrWhiteSpace(meta.SectionCode) && meta.MatchStatus == "manual")
            {
                if (activeCodes.Contains(meta.SectionCode))
                {
                    sectionCode = meta.SectionCode;
                    matchStatus = "manual";
                }
                else
                {
                    // A manually confirmed target that is no longer an active section of
                    // the captured year and cycle is reported as stale and never honoured.
                    sectionCode = null;
                    matchStatus = "stale";
                    staleTarget = meta.SectionCode;
                }
            }
            else if (confirmedDict.TryGetValue(sourceName, out string? confirmedCode)
                && activeCodes.Contains(confirmedCode))
            {
                sectionCode = confirmedCode;
                matchStatus = "confirmed";
            }
            else if (confirmedDict.TryGetValue(sourceName, out string? staleConfirmed))
            {
                sectionCode = null;
                matchStatus = "stale";
                staleTarget = staleConfirmed;
            }
            else
            {
                sectionCode = resolution.SectionCode;
                matchStatus = resolution.MatchStatus;
            }

            items.Add(new FetSectionItem(
                sourceName,
                sectionCode,
                matchStatus,
                suggestedCode,
                candidates,
                stats.Lessons,
                stats.Teachers.Count,
                stats.Teachers.Order(StringComparer.Ordinal).ToList(),
                stats.Subgroups.Order(StringComparer.Ordinal).ToList(),
                staleTarget));
        }

        return items
            .OrderBy(i => i.MatchStatus is "unmatched" or "ambiguous" or "alias-suggested" or "suggested" or "stale" ? 0 : 1)
            .ThenBy(i => i.SourceName, StringComparer.Ordinal)
            .ToList();
    }

    private static string ExtractSourceClassName(StudentGroupReference group) =>
        FetSectionNames.ExtractBaseClassName(group.OriginalLabel ?? group.ClassName);
}
