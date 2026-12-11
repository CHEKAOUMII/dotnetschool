using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using Pencil2.Application.Data;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.Teachers;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;

namespace Pencil2.Application.ImportCenter.Fet;

public sealed class FetTimetableCommitter : IKindImportCommitter
{
    private const int MaxJsonBytes = 5 * 1024 * 1024;

    private static readonly IReadOnlyDictionary<string, string?> EmptyMetadata =
        new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

    private readonly ITimetableDataStore _timetableStore;
    private readonly ITeacherImportStore _teacherStore;
    private readonly ISubjectAliasStore? _subjectAliasStore;
    private readonly ITimetableWorkspaceSession? _workspaceSession;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _clock;
    private readonly ISectionStore? _sectionStore;
    private readonly IFetSectionMappingStore? _sectionMappingStore;

    public FetTimetableCommitter(
        ITimetableDataStore timetableStore,
        ITeacherImportStore teacherStore,
        IUnitOfWork unitOfWork,
        ISubjectAliasStore? subjectAliasStore = null,
        ITimetableWorkspaceSession? workspaceSession = null,
        TimeProvider? clock = null,
        ISectionStore? sectionStore = null,
        IFetSectionMappingStore? sectionMappingStore = null)
    {
        ArgumentNullException.ThrowIfNull(timetableStore);
        ArgumentNullException.ThrowIfNull(teacherStore);
        ArgumentNullException.ThrowIfNull(unitOfWork);
        _timetableStore = timetableStore;
        _teacherStore = teacherStore;
        _unitOfWork = unitOfWork;
        _subjectAliasStore = subjectAliasStore;
        _workspaceSession = workspaceSession;
        _clock = clock ?? TimeProvider.System;
        _sectionStore = sectionStore;
        _sectionMappingStore = sectionMappingStore;
    }


    public FetTimetableCommitter(
        ITimetableDataStore timetableStore,
        ITeacherImportStore teacherStore,
        IUnitOfWork unitOfWork,
        ISubjectAliasStore? subjectAliasStore,
        TimeProvider? clock)
        : this(timetableStore, teacherStore, unitOfWork, subjectAliasStore, workspaceSession: null, clock)
    {
    }

    public FetTimetableCommitter(
        ITimetableDataStore timetableStore,
        ITeacherImportStore teacherStore,
        IUnitOfWork unitOfWork,
        TimeProvider? clock)
        : this(timetableStore, teacherStore, unitOfWork, subjectAliasStore: null, workspaceSession: null, clock: clock)
    {
    }

    public ImportKind Kind => ImportKind.FetTimetable;

    public Task<ImportCommitResult> CommitAsync(
        IReadOnlyList<ImportRow> validRows,
        ImportReviewReport review,
        ImportContext context,
        CancellationToken ct = default) =>
        CommitAsync(validRows, review, context, EmptyMetadata, sourceSha256: null, ct);

    public Task<ImportCommitResult> CommitAsync(
        IReadOnlyList<ImportRow> validRows,
        ImportReviewReport review,
        ImportContext context,
        IReadOnlyDictionary<string, string?> metadata,
        string? sourceSha256,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(validRows);
        ArgumentNullException.ThrowIfNull(review);
        ArgumentNullException.ThrowIfNull(context);

        var parameters = new CommitParameters(
            review,
            context,
            metadata ?? EmptyMetadata,
            sourceSha256);
        return _unitOfWork.ExecuteAsync(token => CommitCoreAsync(validRows, parameters, token), ct);
    }

    private async Task<ImportCommitResult> CommitCoreAsync(
        IReadOnlyList<ImportRow> validRows,
        CommitParameters parameters,
        CancellationToken ct)
    {
        List<ImportRow> sessionRows = SelectSessionRows(validRows, parameters.Context.CycleCode);
        if (sessionRows.Count == 0)
        {
            return CreateEmptyResult(validRows.Count, parameters);
        }

        // Replacing an existing cycle document needs the explicit confirmation the
        // validator warns about. The pipeline enforces it too; keep the committer
        // safe when called directly.
        TimetableDataRow? existing = await _timetableStore
            .GetAsync(parameters.Context.SchoolYear, parameters.Context.CycleCode, ct)
            .ConfigureAwait(false);

        if (!parameters.Context.ChangesConfirmed && existing is not null)
        {
            throw new ImportCommitException(FetTimetableErrorCodes.ReplacesExisting);
        }

        string json = await CreateDocumentJsonAsync(sessionRows, parameters, existing, ct).ConfigureAwait(false);
        await _timetableStore
            .UpsertAsync(
                parameters.Context.SchoolYear,
                parameters.Context.CycleCode,
                json,
                expectedRevision: existing?.Revision,
                expectedGenerationId: existing?.GenerationId,
                policyJson: existing?.PolicyJson,
                ct: ct)
            .ConfigureAwait(false);

        _workspaceSession?.NotifyExternalModification(
            parameters.Context.SchoolYear,
            parameters.Context.CycleCode);

        return CreateSavedResult(sessionRows.Count, validRows.Count, parameters);
    }

    // Defensive session filter, mirroring the validator (which the pipeline
    // re-runs before commit): conflicting and unresolved-in-mixed rows are
    // never written, pure foreign rows are skipped, and wholly unknown rows
    // of a non-mixed selection keep the legacy keep-with-warning behaviour.
    private static List<ImportRow> SelectSessionRows(
        IReadOnlyList<ImportRow> validRows,
        string sessionCycle)
    {
        FetRowCycleClassification[] classifications = validRows
            .Select(FetTimetableRowRules.ClassifyRow)
            .ToArray();
        bool outsideCycleEvidence = FetTimetableRowRules.FileHasOutsideCycleEvidence(classifications, sessionCycle);

        var sessionRows = new List<ImportRow>(validRows.Count);
        for (int index = 0; index < validRows.Count; index++)
        {
            FetRowCycleClassification classification = classifications[index];
            if (classification.HasConflict
                || FetTimetableRowRules.ShouldRejectUnresolved(classification, outsideCycleEvidence)
                || !FetTimetableRowRules.IsInSessionCycle(classification, sessionCycle))
            {
                continue;
            }

            sessionRows.Add(validRows[index]);
        }

        return sessionRows;
    }

    private async Task<string> CreateDocumentJsonAsync(
        IReadOnlyList<ImportRow> rows,
        CommitParameters parameters,
        TimetableDataRow? existing,
        CancellationToken ct)
    {
        var validation = parameters.Review.ValidationPayload as FetValidationPayload;
        Func<string, FetTeacherResolution> resolveTeacher;
        if (validation is not null)
        {
            resolveTeacher = validation.ResolveTeacher;
        }
        else
        {
            (IReadOnlyList<Teacher> teachers, IReadOnlyList<TeacherAlias> aliases) =
                await LoadTeacherDirectoryAsync(parameters.Context.SchoolYear, ct).ConfigureAwait(false);
            resolveTeacher = FetTeacherResolver.CreateDirectory(teachers, aliases).Resolve;
        }

        IReadOnlyList<SubjectAlias> subjectAliases = validation?.SubjectAliases
            ?? (_subjectAliasStore is not null
                ? await _subjectAliasStore.ListByCycleAsync(parameters.Context.CycleCode, ct).ConfigureAwait(false)
                : []);
        IReadOnlyList<Section> sections = _sectionStore is not null
            ? await _sectionStore.ListActiveByYearAndCycleAsync(parameters.Context.SchoolYear, parameters.Context.CycleCode, ct).ConfigureAwait(false)
            : [];
        IReadOnlyList<SectionAlias> sectionAliases = _sectionStore is not null
            ? await _sectionStore.ListAliasesByCycleAsync(parameters.Context.CycleCode, ct).ConfigureAwait(false)
            : [];
        IReadOnlyList<FetSectionMapping> confirmedMappings = _sectionMappingStore is not null
            ? await _sectionMappingStore.ListByYearAndCycleAsync(parameters.Context.SchoolYear, parameters.Context.CycleCode, ct).ConfigureAwait(false)
            : [];

        Dictionary<string, FetTeacherMetadata> teacherMetadata = BuildTeacherMetadata(rows, resolveTeacher);
        Dictionary<string, FetSubjectMetadata> subjectMetadata = BuildSubjectMetadata(rows, subjectAliases);
        Dictionary<string, TimetableSectionMeta> sectionMetadata = BuildSectionMetadata(rows, sections, sectionAliases, confirmedMappings, existing);

        string json = TimetableDocumentCodec.Encode(BuildDocument(rows, teacherMetadata, subjectMetadata, sectionMetadata, parameters, existing));
        EnsureWithinSizeLimit(json);
        return json;
    }

    private async Task<(IReadOnlyList<Teacher>, IReadOnlyList<TeacherAlias>)> LoadTeacherDirectoryAsync(
        string schoolYear,
        CancellationToken ct)
    {
        IReadOnlyList<Teacher> teachers = await _teacherStore
            .ListByYearAsync(schoolYear, ct)
            .ConfigureAwait(false);
        IReadOnlyList<TeacherAlias> aliases = await _teacherStore
            .ListAliasesAsync(schoolYear, ct)
            .ConfigureAwait(false);
        return (teachers, aliases);
    }

    private static Dictionary<string, FetTeacherMetadata> BuildTeacherMetadata(
        IReadOnlyList<ImportRow> rows,
        Func<string, FetTeacherResolution> resolveTeacher)
    {
        string[] sourceNames = rows
            .Select(row => FetTimetableRowRules.ReadText(row, "teacher_raw"))
            .Where(name => name.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (sourceNames.Length == 0)
        {
            return [];
        }

        return sourceNames.ToDictionary(
            name => $"tafwij:{name}",
            name => CreateTeacherMetadata(name, resolveTeacher(name)),
            StringComparer.Ordinal);
    }

    private static Dictionary<string, FetSubjectMetadata> BuildSubjectMetadata(
        IReadOnlyList<ImportRow> rows,
        IReadOnlyList<SubjectAlias> subjectAliases)
    {
        var subjects = new Dictionary<string, FetSubjectMetadata>(StringComparer.Ordinal);
        var grouped = rows
            .Select(row =>
            {
                string subject = FetTimetableRowRules.ReadText(row, "subject");
                string subjectRaw = FetTimetableRowRules.ReadText(row, "subject_raw");
                if (subject.Length == 0)
                {
                    subject = subjectRaw;
                }

                return new
                {
                    Subject = subject,
                    SubjectRaw = subjectRaw,
                    TeacherRaw = FetTimetableRowRules.ReadText(row, "teacher_raw")
                };
            })
            .Where(x => x.Subject.Length > 0)
            .GroupBy(x => x.Subject, StringComparer.Ordinal);

        foreach (var group in grouped)
        {
            string sourceName = group.Key;
            string? rawCode = group.Select(x => x.SubjectRaw).FirstOrDefault(r => r.Length > 0);
            FetSubjectResolution resolution = FetSubjectResolver.Resolve(sourceName, rawCode, subjectAliases);
            string[] teacherKeys = group
                .Select(x => x.TeacherRaw)
                .Where(name => name.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .Select(name => $"tafwij:{name}")
                .Order(StringComparer.Ordinal)
                .ToArray();

            subjects[sourceName] = new FetSubjectMetadata(
                sourceName,
                resolution.SubjectCode,
                resolution.MatchStatus,
                resolution.SuggestedCode,
                group.Count(),
                teacherKeys);
        }

        return subjects;
    }

    private static FetTeacherMetadata CreateTeacherMetadata(
        string sourceName,
        FetTeacherResolution resolution)
    {
        string key = $"tafwij:{sourceName}";
        string sourceDisplayName = sourceName.Replace('_', ' ');
        string displayName = resolution.IsMatched ? resolution.TeacherName ?? sourceDisplayName : sourceDisplayName;
        return new FetTeacherMetadata(
            key,
            key,
            displayName,
            sourceName,
            sourceDisplayName,
            resolution.TeacherId,
            resolution.IsMatched ? resolution.TeacherName : null,
            resolution.MatchStatus,
            resolution.CandidateTeacherIds);
    }

    private TimetableDocument BuildDocument(
        IReadOnlyList<ImportRow> rows,
        IReadOnlyDictionary<string, FetTeacherMetadata> teacherMetadata,
        IReadOnlyDictionary<string, FetSubjectMetadata> subjectMetadata,
        IReadOnlyDictionary<string, TimetableSectionMeta> sectionMetadata,
        CommitParameters parameters,
        TimetableDataRow? existing)
    {
        FetTeacherMetadata[] orderedTeacherMetadata = OrderTeacherMetadata(teacherMetadata.Values);
        var teacherMetaList = orderedTeacherMetadata.Select(m => new TimetableTeacherMeta
        {
            Key = m.Key,
            Name = m.Key,
            DisplayName = m.DisplayName,
            SourceName = m.SourceName,
            SourceDisplayName = m.SourceDisplayName,
            TeacherId = m.TeacherId,
            TeacherName = m.TeacherName,
            MatchStatus = m.MatchStatus,
            CandidateTeacherIds = m.CandidateTeacherIds
        }).ToList();

        var teacherMetaByKey = teacherMetadata.ToDictionary(
            pair => pair.Key,
            pair => new TimetableTeacherMeta
            {
                Key = pair.Value.Key,
                Name = pair.Value.Key,
                DisplayName = pair.Value.DisplayName,
                SourceName = pair.Value.SourceName,
                SourceDisplayName = pair.Value.SourceDisplayName,
                TeacherId = pair.Value.TeacherId,
                TeacherName = pair.Value.TeacherName,
                MatchStatus = pair.Value.MatchStatus,
                CandidateTeacherIds = pair.Value.CandidateTeacherIds
            },
            StringComparer.Ordinal);

        var subjectMetaBySource = subjectMetadata.ToDictionary(
            pair => pair.Key,
            pair => new TimetableSubjectMeta
            {
                SourceName = pair.Value.SourceName,
                SubjectCode = pair.Value.SubjectCode,
                MatchStatus = pair.Value.MatchStatus,
                SuggestedCode = pair.Value.SuggestedCode,
                LessonCount = pair.Value.LessonCount,
                TeacherKeys = pair.Value.TeacherKeys
            },
            StringComparer.Ordinal);

        string[] unresolvedSubjectSources = subjectMetadata.Values
            .Where(s => s.SubjectCode is null)
            .Select(s => s.SourceName)
            .Order(StringComparer.Ordinal)
            .ToArray();

        string[] unresolvedTeacherKeys = UnresolvedTeacherKeys(orderedTeacherMetadata);

        var activities = BuildActivities(rows, teacherMetadata, subjectMetadata, sectionMetadata);

        Dictionary<string, JsonElement>? extensionData = null;
        if (existing is not null && !string.IsNullOrWhiteSpace(existing.DataJson))
        {
            if (TimetableDocumentCodec.TryDecode(existing.DataJson, out var existingDoc, out _)
                && existingDoc?.ExtensionData is not null)
            {
                extensionData = new Dictionary<string, JsonElement>(existingDoc.ExtensionData, StringComparer.Ordinal);
            }
        }

        string[] unresolvedSectionSources = sectionMetadata.Values
            .Where(s => string.IsNullOrWhiteSpace(s.SectionCode))
            .Select(s => s.SourceName)
            .Order(StringComparer.Ordinal)
            .ToArray();

        var document = new TimetableDocument
        {
            Version = TimetableDocument.CurrentVersion,
            Teachers = teacherMetaList,
            TeacherMetaByKey = teacherMetaByKey,
            SubjectMetaBySource = subjectMetaBySource,
            SectionMetaBySource = sectionMetadata,
            UnresolvedTeacherKeys = unresolvedTeacherKeys,
            UnresolvedSubjectSources = unresolvedSubjectSources,
            UnresolvedSectionSources = unresolvedSectionSources,
            Subjects = DistinctRowValues(rows, "subject"),
            Classes = DistinctClasses(rows),
            Source = CreateSourceMetadata(parameters),
            Activities = activities,
            ExtensionData = extensionData,
        };

        document.Timetables = TimetableDocumentCodec.BuildTimetablesProjection(document);
        return document;
    }

    private TimetableSourceMetadata CreateSourceMetadata(CommitParameters parameters)
    {
        FetTimetableSource source = CreateSource(parameters);
        return new TimetableSourceMetadata
        {
            Format = source.Format, SourceKind = source.SourceKind, FetVersion = source.FetVersion,
            FileName = source.FileName, Sha256 = source.Sha256, CompanionFileName = source.CompanionFileName,
            CompanionSha256 = source.CompanionSha256, SchoolCode = source.SchoolCode,
            CycleCode = source.CycleCode, ImportedAt = source.ImportedAt, ImportedBy = source.ImportedBy
        };
    }

    private static Dictionary<string, TimetableSectionMeta> BuildSectionMetadata(
        IReadOnlyList<ImportRow> rows,
        IReadOnlyList<Section> sections,
        IReadOnlyList<SectionAlias> aliases,
        IReadOnlyList<FetSectionMapping> confirmedMappings,
        TimetableDataRow? existing)
    {
        var result = new Dictionary<string, TimetableSectionMeta>(StringComparer.Ordinal);
        var confirmedDict = confirmedMappings.ToDictionary(m => m.SourceName, m => m.SectionCode, StringComparer.Ordinal);
        var activeCodes = new HashSet<string>(
            sections.Where(s => s.IsActive && !string.IsNullOrWhiteSpace(s.SectionCode))
                .Select(s => s.SectionCode),
            StringComparer.OrdinalIgnoreCase);

        Dictionary<string, TimetableSectionMeta>? existingSectionMeta = null;
        if (existing is not null && !string.IsNullOrWhiteSpace(existing.DataJson)
            && TimetableDocumentCodec.TryDecode(existing.DataJson, out var existingDoc, out _)
            && existingDoc?.SectionMetaBySource is not null)
        {
            existingSectionMeta = new Dictionary<string, TimetableSectionMeta>(existingDoc.SectionMetaBySource, StringComparer.Ordinal);
        }

        var sourceClassNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (ImportRow row in rows)
        {
            foreach (var g in FetTimetableRowRules.ExtractStudentGroups(row))
            {
                string baseName = ExtractBaseClassName(g);
                if (baseName.Length > 0)
                {
                    sourceClassNames.Add(baseName);
                }
            }
        }

        foreach (string sourceName in sourceClassNames)
        {
            if (existingSectionMeta is not null && existingSectionMeta.TryGetValue(sourceName, out var prevMeta)
                && prevMeta.MatchStatus == "manual" && !string.IsNullOrWhiteSpace(prevMeta.SectionCode)
                && activeCodes.Contains(prevMeta.SectionCode))
            {
                result[sourceName] = prevMeta;
                continue;
            }

            if (confirmedDict.TryGetValue(sourceName, out string? confirmedCode)
                && activeCodes.Contains(confirmedCode))
            {
                result[sourceName] = new TimetableSectionMeta
                {
                    SourceName = sourceName,
                    SectionCode = confirmedCode,
                    MatchStatus = "confirmed",
                    SuggestedCode = null,
                    CandidateSectionCodes = [confirmedCode],
                };
                continue;
            }

            FetSectionResolution resolution = FetSectionResolver.Resolve(sourceName, sections, aliases, confirmedMappings);
            result[sourceName] = new TimetableSectionMeta
            {
                SourceName = sourceName,
                SectionCode = resolution.SectionCode,
                MatchStatus = resolution.MatchStatus,
                SuggestedCode = resolution.SuggestedCode,
                CandidateSectionCodes = resolution.CandidateSectionCodes,
            };
        }

        return result;
    }

    private static string ExtractBaseClassName(StudentGroupReference group) =>
        FetSectionNames.ExtractBaseClassName(group.OriginalLabel ?? group.ClassName);

    private static List<TimetableActivity> BuildActivities(
        IReadOnlyList<ImportRow> rows,
        IReadOnlyDictionary<string, FetTeacherMetadata> teachers,
        IReadOnlyDictionary<string, FetSubjectMetadata> subjects,
        IReadOnlyDictionary<string, TimetableSectionMeta> sectionMetadata)
    {
        var activities = new List<TimetableActivity>();
        // Merge candidates indexed by the former linear-scan predicate minus
        // contiguity, then by end slot: mergeKey -> endSlot -> activity indices.
        // The greatest index wins, matching the old LastOrDefault scan, and a
        // disjoint interval simply registers under its own end slot.
        var mergeIndex = new Dictionary<string, Dictionary<int, SortedSet<int>>>(StringComparer.Ordinal);

        foreach (ImportRow row in rows.OrderBy(r => FetTimetableRowRules.ReadText(r, "slot_key"), StringComparer.Ordinal))
        {
            string teacherKey = $"tafwij:{FetTimetableRowRules.ReadText(row, "teacher_raw")}";
            string subject = FetTimetableRowRules.ReadText(row, "subject");
            if (subject.Length == 0) { subject = FetTimetableRowRules.ReadText(row, "subject_raw"); }
            subjects.TryGetValue(subject, out FetSubjectMetadata? metadata);
            string students = FetTimetableRowRules.ReadText(row, "students_all");
            if (students.Length == 0) { students = FetTimetableRowRules.ReadText(row, "students"); }
            string groupKey = row.Values.GetValueOrDefault("student_sets") ?? students;
            string period = FetTimetableRowRules.ReadText(row, "period");
            var span = new TimetableSpan(FetTimetableRowRules.ReadText(row, "day_ar"),
                period.Equals("morning", StringComparison.OrdinalIgnoreCase) ? DayPeriod.Morning : DayPeriod.Afternoon,
                FetTimetableRowRules.ReadText(row, "slot_key"), 1);
            string sourceId = FetTimetableRowRules.ReadText(row, "activity_id");
            string tag = FetTimetableRowRules.ReadText(row, "tag");
            RoomIdentity room = RoomIdentity.Create(FetTimetableRowRules.ReadText(row, "room"));
            teachers.TryGetValue(teacherKey, out FetTeacherMetadata? teacherMetadata);
            TeacherIdentity? teacher = teacherMetadata is null ? null : new TeacherIdentity(
                teacherKey, teacherMetadata.TeacherId, teacherMetadata.DisplayName, teacherMetadata.TeacherName,
                teacherMetadata.SourceName, teacherMetadata.SourceDisplayName, teacherMetadata.MatchStatus,
                teacherMetadata.CandidateTeacherIds);

            string? mergeKey = sourceId.Length > 0
                ? MergeActivityKey(sourceId, teacherKey, subject, groupKey, room, tag, span)
                : null;
            if (mergeKey is not null
                && TryFindMergeCandidate(
                    mergeIndex, mergeKey, SlotNumber(span.StartSlot), activities,
                    out int mergePosition, out TimetableActivity previous))
            {
                RemoveMergeRegistration(
                    mergeIndex, mergeKey,
                    SlotNumber(previous.Span.StartSlot) + previous.Span.Duration, mergePosition);
                TimetableActivity merged = previous.WithSpan(new TimetableSpan(
                    span.Day, span.Period, previous.Span.StartSlot, previous.Span.Duration + 1));
                activities[mergePosition] = merged;
                AddMergeRegistration(
                    mergeIndex, mergeKey,
                    SlotNumber(merged.Span.StartSlot) + merged.Span.Duration, mergePosition);
                continue;
            }

            var parsedGroups = FetTimetableRowRules.ExtractStudentGroups(row);
            var resolvedGroups = new List<StudentGroupReference>(parsedGroups.Count);
            foreach (var g in parsedGroups)
            {
                string baseName = ExtractBaseClassName(g);
                if (sectionMetadata.TryGetValue(baseName, out var sMeta) && !string.IsNullOrWhiteSpace(sMeta.SectionCode))
                {
                    resolvedGroups.Add(new StudentGroupReference(sMeta.SectionCode, g.Subgroup, g.OriginalLabel));
                }
                else
                {
                    resolvedGroups.Add(g);
                }
            }

            string identity = string.Join("\u001f", teacherKey, subject, students, span.Day, span.Period, span.StartSlot, sourceId, tag, FetTimetableRowRules.ReadText(row, "room"), activities.Count);
            string id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))).ToLowerInvariant();
            var activity = new TimetableActivity(id, teacherKey,
                new SubjectIdentity(metadata?.SubjectCode, subject, subject, metadata?.MatchStatus ?? "unmatched", metadata?.SuggestedCode),
                students, room, span,
                teacher: teacher, studentGroups: resolvedGroups, sourceMetadata: ActivitySourceMetadata.FromFet(sourceId, tag));
            int activityIndex = activities.Count;
            activities.Add(activity);
            if (mergeKey is not null)
            {
                AddMergeRegistration(
                    mergeIndex, mergeKey, SlotNumber(span.StartSlot) + span.Duration, activityIndex);
            }
        }
        return activities;
    }

    private static string MergeActivityKey(
        string sourceId,
        string teacherKey,
        string subject,
        string students,
        RoomIdentity room,
        string tag,
        TimetableSpan span) =>
        string.Join(
            "\u001f",
            sourceId,
            teacherKey,
            subject,
            students,
            room.OriginalLabel,
            room.NormalizedKey,
            tag,
            span.Day,
            span.Period.ToString());

    private static bool TryFindMergeCandidate(
        Dictionary<string, Dictionary<int, SortedSet<int>>> mergeIndex,
        string mergeKey,
        int endSlot,
        List<TimetableActivity> activities,
        out int activityIndex,
        out TimetableActivity previous)
    {
        activityIndex = -1;
        previous = null!;
        if (!mergeIndex.TryGetValue(mergeKey, out Dictionary<int, SortedSet<int>>? byEndSlot)
            || !byEndSlot.TryGetValue(endSlot, out SortedSet<int>? candidates)
            || candidates.Count == 0)
        {
            return false;
        }

        activityIndex = candidates.Max;
        previous = activities[activityIndex];
        return true;
    }

    private static void AddMergeRegistration(
        Dictionary<string, Dictionary<int, SortedSet<int>>> mergeIndex,
        string mergeKey,
        int endSlot,
        int activityIndex)
    {
        if (!mergeIndex.TryGetValue(mergeKey, out Dictionary<int, SortedSet<int>>? byEndSlot))
        {
            byEndSlot = [];
            mergeIndex[mergeKey] = byEndSlot;
        }

        if (!byEndSlot.TryGetValue(endSlot, out SortedSet<int>? candidates))
        {
            candidates = [];
            byEndSlot[endSlot] = candidates;
        }

        candidates.Add(activityIndex);
    }

    private static void RemoveMergeRegistration(
        Dictionary<string, Dictionary<int, SortedSet<int>>> mergeIndex,
        string mergeKey,
        int endSlot,
        int activityIndex)
    {
        if (mergeIndex.TryGetValue(mergeKey, out Dictionary<int, SortedSet<int>>? byEndSlot)
            && byEndSlot.TryGetValue(endSlot, out SortedSet<int>? candidates))
        {
            candidates.Remove(activityIndex);
        }
    }
    private static int SlotNumber(string slot) =>
        int.TryParse(slot.AsSpan(1), out int number) ? number : 0;

    private static FetTeacherMetadata[] OrderTeacherMetadata(IEnumerable<FetTeacherMetadata> teachers) =>
        teachers
            .OrderBy(
                teacherMetadata => teacherMetadata.DisplayName,
                StringComparer.Create(CultureInfo.GetCultureInfo("ar"), false))
            .ThenBy(teacherMetadata => teacherMetadata.Key, StringComparer.Ordinal)
            .ToArray();

    private static string[] DistinctRowValues(IReadOnlyList<ImportRow> rows, string key) =>
        rows.Select(row => FetTimetableRowRules.ReadText(row, key))
            .Where(text => text.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();

    private static string[] DistinctClasses(IReadOnlyList<ImportRow> rows) =>
        rows.SelectMany(FetTimetableRowRules.ExtractClasses)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();

    private static string[] UnresolvedTeacherKeys(IReadOnlyList<FetTeacherMetadata> teachers) =>
        teachers
            .Where(teacherMetadata => teacherMetadata.TeacherId is null)
            .Select(teacherMetadata => teacherMetadata.Key)
            .Order(StringComparer.Ordinal)
            .ToArray();

    private static void EnsureWithinSizeLimit(string json)
    {
        if (Encoding.UTF8.GetByteCount(json) > MaxJsonBytes)
        {
            throw new ImportCommitException(FetTimetableErrorCodes.TimetableTooLarge);
        }
    }

    private ImportCommitResult CreateEmptyResult(int rowsSkipped, CommitParameters parameters) =>
        new(
            Kind,
            parameters.Review.FileName,
            CommittedRows: 0,
            SkippedRows: parameters.Review.Rejects.Count + rowsSkipped,
            Rejects: parameters.Review.Rejects,
            SaveState: ImportSaveState.NoneSaved);

    private ImportCommitResult CreateSavedResult(
        int committedRows,
        int acceptedRows,
        CommitParameters parameters) =>
        new(
            Kind,
            parameters.Review.FileName,
            CommittedRows: committedRows,
            SkippedRows: parameters.Review.Rejects.Count
                + (acceptedRows - committedRows),
            Rejects: parameters.Review.Rejects,
            SaveState: parameters.Review.Rejects.Count > 0
                ? ImportSaveState.PartiallySaved
                : ImportSaveState.FullySaved);

    private FetTimetableSource CreateSource(CommitParameters parameters) =>
        new(
            MetadataText(parameters, "format", "fet"),
            MetadataText(parameters, "source_kind", "fet"),
            MetadataText(parameters, "fet_version"),
            parameters.Review.FileName,
            parameters.SourceSha256 ?? string.Empty,
            CompanionFileName(MetadataText(parameters, "companion_path")),
            MetadataText(parameters, "companion_sha256"),
            MetadataText(parameters, "school_code"),
            parameters.Context.CycleCode,
            _clock.GetUtcNow().UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
            parameters.Context.ActorUserId);

    private static string CompanionFileName(string path) =>
        path.Length == 0 ? string.Empty : Path.GetFileName(path);

    private static string MetadataText(
        CommitParameters parameters,
        string key,
        string fallback = "") =>
        parameters.Metadata.TryGetValue(key, out string? text) ? text?.Trim() ?? fallback : fallback;

    private sealed record CommitParameters(
        ImportReviewReport Review,
        ImportContext Context,
        IReadOnlyDictionary<string, string?> Metadata,
        string? SourceSha256);

    public sealed record FetSubjectMetadata(
        string SourceName,
        string? SubjectCode,
        string MatchStatus,
        string? SuggestedCode,
        int LessonCount,
        IReadOnlyList<string> TeacherKeys);

    private sealed record FetTeacherMetadata(
        string Key,
        string Name,
        string DisplayName,
        string SourceName,
        string SourceDisplayName,
        int? TeacherId,
        string? TeacherName,
        string MatchStatus,
        IReadOnlyList<int> CandidateTeacherIds);

    private sealed record FetTimetableSource(
        string Format,
        string SourceKind,
        string FetVersion,
        string FileName,
        string Sha256,
        string CompanionFileName,
        string CompanionSha256,
        string SchoolCode,
        string CycleCode,
        string ImportedAt,
        long ImportedBy);
}
