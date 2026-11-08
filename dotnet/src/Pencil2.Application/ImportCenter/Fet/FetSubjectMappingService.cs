using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Application.Grading;
using Pencil2.Application.Staff;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;

namespace Pencil2.Application.ImportCenter.Fet;

public sealed record FetSubjectCatalogOption(string Code, string Label);

public sealed record FetSubjectItem(
    string SourceName,
    string? SubjectCode,
    string MatchStatus,
    string? SuggestedCode,
    int LessonCount,
    int TeacherCount,
    IReadOnlyList<string> TeacherNames);

public sealed record FetSubjectMappingReport(
    IReadOnlyList<FetSubjectItem> Items,
    IReadOnlyList<FetSubjectCatalogOption> InstitutionSubjects,
    IReadOnlyList<FetSubjectCatalogOption> OtherSubjects);

/// <summary>
/// Reviews unresolved FET subjects and saves mappings into subject_aliases per education cycle.
/// </summary>
public sealed class FetSubjectMappingService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };

    private readonly ISubjectAliasStore _subjectAliasStore;
    private readonly ITeacherImportStore _teacherStore;
    private readonly ITimetableDataStore _timetableStore;
    private readonly ISchoolYearProvider _schoolYearProvider;
    private readonly IActorProvider _actorProvider;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IImportLifecycleAuditSink _auditSink;
    private readonly IAcademicWriteGuard _guard;

    private sealed record MappingDestination(string SchoolYear, string CycleCode, long ActorUserId);

    public FetSubjectMappingService(
        ISubjectAliasStore subjectAliasStore,
        ITeacherImportStore teacherStore,
        ITimetableDataStore timetableStore,
        ISchoolYearProvider schoolYearProvider,
        IActorProvider actorProvider,
        IUnitOfWork unitOfWork,
        IImportLifecycleAuditSink auditSink,
        IAcademicWriteGuard? guard = null)
    {
        ArgumentNullException.ThrowIfNull(subjectAliasStore);
        ArgumentNullException.ThrowIfNull(teacherStore);
        ArgumentNullException.ThrowIfNull(timetableStore);
        ArgumentNullException.ThrowIfNull(schoolYearProvider);
        ArgumentNullException.ThrowIfNull(actorProvider);
        ArgumentNullException.ThrowIfNull(unitOfWork);
        ArgumentNullException.ThrowIfNull(auditSink);
        _subjectAliasStore = subjectAliasStore;
        _teacherStore = teacherStore;
        _timetableStore = timetableStore;
        _schoolYearProvider = schoolYearProvider;
        _actorProvider = actorProvider;
        _unitOfWork = unitOfWork;
        _auditSink = auditSink;
        _guard = guard ?? new AcademicWriteGuard(actorProvider, () => PermissiveSchoolYearCalendarSnapshot.Instance);
    }

    /// <summary>
    /// Loads all FET subjects present in the active timetable document, categorized with
    /// lesson/teacher counts, current resolution status, and catalog options.
    /// </summary>
    public async Task<FetSubjectMappingReport> GetAllAsync(CancellationToken ct = default)
    {
        MappingDestination? destination = await GetReadableDestinationAsync(ct).ConfigureAwait(true);
        if (destination is null)
        {
            return new FetSubjectMappingReport([], [], []);
        }

        return await Task.Run(() => ReadReportAsync(destination, null, ct), ct).ConfigureAwait(false);
    }

    public async Task<FetSubjectMappingReport> GetAllAsync(FetMappingReadData snapshot, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        MappingDestination? destination = await GetReadableDestinationAsync(ct).ConfigureAwait(true);
        if (destination is null || destination.SchoolYear != snapshot.SchoolYear
            || !string.Equals(destination.CycleCode, snapshot.CycleCode, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The FET mapping snapshot no longer matches the active destination.");
        }

        return await Task.Run(() => ReadReportAsync(destination, snapshot, ct), ct).ConfigureAwait(false);
    }

    private async Task<FetSubjectMappingReport> ReadReportAsync(
        MappingDestination destination, FetMappingReadData? snapshot, CancellationToken ct)
    {
        TimetableDataRow? timetable = snapshot is not null
            ? snapshot.Timetable
            : await _timetableStore.GetAsync(destination.SchoolYear, destination.CycleCode, ct).ConfigureAwait(false);
        if (timetable is null || string.IsNullOrWhiteSpace(timetable.DataJson))
        {
            return new FetSubjectMappingReport([], [], []);
        }

        if (JsonNode.Parse(timetable.DataJson) is not JsonObject root)
        {
            return new FetSubjectMappingReport([], [], []);
        }

        IReadOnlyList<SubjectAlias> aliases = await _subjectAliasStore
            .ListByCycleAsync(destination.CycleCode, ct)
            .ConfigureAwait(false);

        IReadOnlyList<Teacher> teachers = snapshot?.Teachers
            ?? await _teacherStore.ListByYearAsync(destination.SchoolYear, ct).ConfigureAwait(false);

        (List<FetSubjectCatalogOption> institutionSubjects, List<FetSubjectCatalogOption> otherSubjects) =
            CategorizeCatalogSubjects(teachers);
        HashSet<string> preferredCodes = institutionSubjects
            .Select(s => s.Code)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        List<FetSubjectItem> items = ExtractSubjectItems(root, aliases, preferredCodes);

        return new FetSubjectMappingReport(items, institutionSubjects, otherSubjects);
    }

    /// <summary>
    /// Saves explicit subject mappings into <c>subject_aliases</c> for the cycle, updates the saved
    /// timetable document (version 3, subjectMetaBySource, lesson subjectCodes), and records an audit event.
    /// </summary>
    public async Task SaveAsync(
        IReadOnlyList<(string SourceName, string SubjectCode)> mappings,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(mappings);
        if (mappings.Count == 0)
        {
            return;
        }

        MappingDestination destination = await GetWritableDestinationAsync(ct).ConfigureAwait(false);
        ValidateMappings(mappings);

        await _unitOfWork.ExecuteAsync(
            token => SaveMappingsWithinUnitOfWorkAsync(mappings, destination, token),
            ct).ConfigureAwait(false);
    }

    private async Task<MappingDestination?> GetReadableDestinationAsync(CancellationToken ct)
    {
        ActorContext actor = _actorProvider.Current;
        AccessPolicy.Require(actor, Capability.PageView("settings-imports"));
        string cycle = AccessPolicy.RequireCycle(actor);
        string? activeYear = await _schoolYearProvider.GetActiveAsync(ct).ConfigureAwait(false);
        string year = activeYear?.Trim() ?? string.Empty;
        return year.Length == 0 ? null : new MappingDestination(year, cycle, actor.UserId);
    }

    private async Task<MappingDestination> GetWritableDestinationAsync(CancellationToken ct)
    {
        ActorContext actor = _actorProvider.Current;
        AccessPolicy.Require(actor, Capability.ImportWrite);
        string cycle = AccessPolicy.RequireCycle(actor);
        string? activeYear = await _schoolYearProvider.GetActiveAsync(ct).ConfigureAwait(false);
        string year = activeYear?.Trim() ?? string.Empty;
        if (year.Length == 0)
        {
            throw new InvalidOperationException("No active school year is available for FET subject mapping.");
        }

        // Closed-year guard enforcement
        _guard.Require(AcademicWriteIntent.ForYear(Capability.ImportWrite, year));

        return new MappingDestination(year, cycle, actor.UserId);
    }

    private static void ValidateMappings(IReadOnlyList<(string SourceName, string SubjectCode)> mappings)
    {
        var sources = new HashSet<string>(StringComparer.Ordinal);
        foreach ((string source, string code) in mappings)
        {
            string normalizedSource = source?.Trim() ?? string.Empty;
            string normalizedCode = code?.Trim().ToUpperInvariant() ?? string.Empty;

            if (normalizedSource.Length == 0 || normalizedCode.Length == 0 || !sources.Add(normalizedSource))
            {
                throw new ArgumentException("Mappings must contain non-empty unique source names and valid subject codes.", nameof(mappings));
            }

            if (!SubjectCatalog.CodeToLabel.ContainsKey(normalizedCode))
            {
                throw new ArgumentException($"Subject code '{code}' is not recognized in SubjectCatalog.", nameof(mappings));
            }
        }
    }

    private async Task SaveMappingsWithinUnitOfWorkAsync(
        IReadOnlyList<(string SourceName, string SubjectCode)> mappings,
        MappingDestination destination,
        CancellationToken ct)
    {
        // 1. Persist to subject_aliases
        foreach ((string sourceName, string subjectCode) in mappings)
        {
            await _subjectAliasStore.UpsertAsync(
                destination.CycleCode,
                sourceName,
                subjectCode.Trim().ToUpperInvariant(),
                "manual:fet",
                ct).ConfigureAwait(false);
        }

        // 2. Load timetable JSON
        TimetableDataRow? timetable = await _timetableStore
            .GetAsync(destination.SchoolYear, destination.CycleCode, ct)
            .ConfigureAwait(false);
        if (timetable is null || string.IsNullOrWhiteSpace(timetable.DataJson))
        {
            throw new InvalidOperationException("The active FET timetable is no longer available.");
        }

        if (JsonNode.Parse(timetable.DataJson) is not JsonObject root)
        {
            throw new InvalidOperationException("The saved timetable JSON could not be parsed.");
        }

        // 3. Upgrade version to 3
        int existingVersion = root["version"]?.GetValue<int?>() ?? 3;
        root["version"] = Math.Max(existingVersion, 3);

        // 4. Update or construct subjectMetaBySource
        EnsureSubjectMetaBySource(root);
        JsonObject metaBySource = root["subjectMetaBySource"]!.AsObject();

        Dictionary<string, string> mappingDict = mappings.ToDictionary(
            m => m.SourceName.Trim(),
            m => m.SubjectCode.Trim().ToUpperInvariant(),
            StringComparer.Ordinal);

        foreach ((string source, string code) in mappingDict)
        {
            if (metaBySource.TryGetPropertyValue(source, out JsonNode? node) && node is JsonObject itemObj)
            {
                itemObj["subjectCode"] = code;
                itemObj["matchStatus"] = "manual";
            }
            else
            {
                metaBySource[source] = new JsonObject
                {
                    ["sourceName"] = source,
                    ["subjectCode"] = code,
                    ["matchStatus"] = "manual",
                    ["suggestedCode"] = null,
                    ["lessonCount"] = 0,
                    ["teacherKeys"] = new JsonArray()
                };
            }
        }

        // 5. Update lessons subjectCode across timetables
        UpdateLessonSubjectCodes(root, mappingDict);
        UpdateActivitySubjectCodes(root, mappingDict);

        // 6. Update unresolvedSubjectSources
        var unresolvedSources = new List<string>();
        foreach ((string src, JsonNode? node) in metaBySource)
        {
            if (node is JsonObject itemObj)
            {
                string? code = itemObj["subjectCode"]?.GetValue<string?>();
                if (string.IsNullOrWhiteSpace(code))
                {
                    unresolvedSources.Add(src);
                }
            }
        }
        unresolvedSources.Sort(StringComparer.Ordinal);
        var unresolvedArray = new JsonArray();
        foreach (string u in unresolvedSources)
        {
            unresolvedArray.Add(JsonValue.Create(u));
        }
        root["unresolvedSubjectSources"] = unresolvedArray;

        // 7. Save document
        await _timetableStore.UpsertAsync(
            destination.SchoolYear,
            destination.CycleCode,
            root.ToJsonString(JsonOptions),
            expectedRevision: timetable.Revision,
            expectedGenerationId: timetable.GenerationId,
            policyJson: timetable.PolicyJson,
            ct: ct).ConfigureAwait(false);

        // 8. Audit event
        await _auditSink.RecordFetSubjectMappingsSavedAsync(
            mappings.Count,
            destination.SchoolYear,
            destination.CycleCode,
            destination.ActorUserId,
            ct).ConfigureAwait(false);
    }

    private static (List<FetSubjectCatalogOption> Institution, List<FetSubjectCatalogOption> Other)
        CategorizeCatalogSubjects(IReadOnlyList<Teacher> teachers)
    {
        var instCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Teacher teacher in teachers)
        {
            string? subj = string.IsNullOrWhiteSpace(teacher.SpecialtySubject)
                ? teacher.Subject
                : teacher.SpecialtySubject;
            string? code = MassarSubjectAliases.ResolveCode(subj);
            if (code is not null)
            {
                instCodes.Add(code);
            }
        }

        CultureInfo arCulture = CultureInfo.GetCultureInfo("ar");
        StringComparer arabicComparer = StringComparer.Create(arCulture, false);
        var institution = new List<FetSubjectCatalogOption>();
        var other = new List<FetSubjectCatalogOption>();

        foreach (var (code, label) in SubjectCatalog.CodeToLabel)
        {
            var opt = new FetSubjectCatalogOption(code, label);
            if (instCodes.Contains(code))
            {
                institution.Add(opt);
            }
            else
            {
                other.Add(opt);
            }
        }

        institution.Sort((a, b) => arabicComparer.Compare(a.Label, b.Label));
        other.Sort((a, b) => arabicComparer.Compare(a.Label, b.Label));

        return (institution, other);
    }

    private static List<FetSubjectItem> ExtractSubjectItems(
        JsonObject root,
        IReadOnlyList<SubjectAlias> aliases,
        IReadOnlyCollection<string>? preferredSubjectCodes = null)
    {
        EnsureSubjectMetaBySource(root, aliases, preferredSubjectCodes);

        var teacherDisplayNames = new Dictionary<string, string>(StringComparer.Ordinal);
        if (root.TryGetPropertyValue("teacherMetaByKey", out JsonNode? tNode) && tNode is JsonObject tMeta)
        {
            foreach ((string key, JsonNode? val) in tMeta)
            {
                if (val is JsonObject tObj)
                {
                    string? disp = tObj["displayName"]?.GetValue<string?>() ?? tObj["sourceName"]?.GetValue<string?>();
                    if (!string.IsNullOrWhiteSpace(disp))
                    {
                        teacherDisplayNames[key] = disp;
                    }
                }
            }
        }

        var items = new List<FetSubjectItem>();
        if (root.TryGetPropertyValue("subjectMetaBySource", out JsonNode? sNode) && sNode is JsonObject sMeta)
        {
            foreach ((string source, JsonNode? node) in sMeta)
            {
                if (node is JsonObject obj)
                {
                    string? subjectCode = obj["subjectCode"]?.GetValue<string?>();
                    string matchStatus = obj["matchStatus"]?.GetValue<string?>() ?? "unmatched";
                    string? suggestedCode = obj["suggestedCode"]?.GetValue<string?>();
                    int lessonCount = obj["lessonCount"]?.GetValue<int>() ?? 0;

                    var teacherNames = new List<string>();
                    if (obj.TryGetPropertyValue("teacherKeys", out JsonNode? keysNode) && keysNode is JsonArray keysArray)
                    {
                        foreach (JsonNode? k in keysArray)
                        {
                            string? keyStr = k?.GetValue<string?>();
                            if (keyStr is not null && teacherDisplayNames.TryGetValue(keyStr, out string? name))
                            {
                                teacherNames.Add(name);
                            }
                            else if (keyStr is not null)
                            {
                                teacherNames.Add(keyStr.Replace("tafwij:", string.Empty, StringComparison.Ordinal));
                            }
                        }
                    }

                    items.Add(new FetSubjectItem(
                        source,
                        subjectCode,
                        matchStatus,
                        suggestedCode,
                        lessonCount,
                        teacherNames.Count,
                        teacherNames));
                }
            }
        }

        return items
            .OrderBy(i => i.SubjectCode is null ? 0 : 1)
            .ThenByDescending(i => i.LessonCount)
            .ThenBy(i => i.SourceName, StringComparer.Ordinal)
            .ToList();
    }

    private static void EnsureSubjectMetaBySource(
        JsonObject root,
        IReadOnlyList<SubjectAlias>? aliases = null,
        IReadOnlyCollection<string>? preferredSubjectCodes = null)
    {
        if (root.TryGetPropertyValue("subjectMetaBySource", out JsonNode? existing) && existing is JsonObject existingMeta)
        {
            if (aliases is not null || preferredSubjectCodes is not null)
            {
                foreach ((string src, JsonNode? node) in existingMeta)
                {
                    if (node is JsonObject itemObj && string.IsNullOrWhiteSpace(itemObj["subjectCode"]?.GetValue<string?>()))
                    {
                        FetSubjectResolution res = FetSubjectResolver.Resolve(src, aliases, preferredSubjectCodes);
                        itemObj["subjectCode"] = res.SubjectCode;
                        itemObj["matchStatus"] = res.MatchStatus;
                        if (res.SuggestedCode is not null || itemObj["suggestedCode"] is null)
                        {
                            itemObj["suggestedCode"] = res.SuggestedCode;
                        }
                    }
                }
            }

            return;
        }

        // Backward compatibility: Compute subject metadata from V2 document
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var teacherKeyMap = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

        if (root.TryGetPropertyValue("timetables", out JsonNode? tNode) && tNode is JsonObject timetables)
        {
            foreach ((string teacherKey, JsonNode? teacherTtNode) in timetables)
            {
                if (teacherTtNode is not JsonObject days)
                {
                    continue;
                }

                foreach ((_, JsonNode? dayNode) in days)
                {
                    if (dayNode is not JsonObject periods)
                    {
                        continue;
                    }

                    ScanPeriod(periods["morning"], teacherKey, counts, teacherKeyMap);
                    ScanPeriod(periods["afternoon"], teacherKey, counts, teacherKeyMap);
                }
            }
        }

        var metaBySource = new JsonObject();
        var unresolved = new List<string>();

        foreach (var (src, count) in counts)
        {
            FetSubjectResolution res = FetSubjectResolver.Resolve(src, aliases, preferredSubjectCodes);
            string[] keys = teacherKeyMap.TryGetValue(src, out HashSet<string>? set)
                ? set.OrderBy(k => k, StringComparer.Ordinal).ToArray()
                : [];

            var keysArray = new JsonArray();
            foreach (string k in keys)
            {
                keysArray.Add(JsonValue.Create(k));
            }

            var itemObj = new JsonObject
            {
                ["sourceName"] = src,
                ["subjectCode"] = res.SubjectCode,
                ["matchStatus"] = res.MatchStatus,
                ["suggestedCode"] = res.SuggestedCode,
                ["lessonCount"] = count,
                ["teacherKeys"] = keysArray,
            };

            metaBySource[src] = itemObj;
            if (res.SubjectCode is null)
            {
                unresolved.Add(src);
            }
        }

        root["subjectMetaBySource"] = metaBySource;

        unresolved.Sort(StringComparer.Ordinal);
        var unresArray = new JsonArray();
        foreach (string u in unresolved)
        {
            unresArray.Add(JsonValue.Create(u));
        }
        root["unresolvedSubjectSources"] = unresArray;
    }

    private static void ScanPeriod(
        JsonNode? periodNode,
        string teacherKey,
        Dictionary<string, int> counts,
        Dictionary<string, HashSet<string>> teacherKeyMap)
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

            string? subject = lesson["subject"]?.GetValue<string?>();
            if (string.IsNullOrWhiteSpace(subject))
            {
                continue;
            }

            counts[subject] = counts.GetValueOrDefault(subject) + 1;
            if (!teacherKeyMap.TryGetValue(subject, out HashSet<string>? set))
            {
                set = new HashSet<string>(StringComparer.Ordinal);
                teacherKeyMap[subject] = set;
            }
            set.Add(teacherKey);
        }
    }

    private static void UpdateLessonSubjectCodes(
        JsonObject root,
        IReadOnlyDictionary<string, string> mappingDict)
    {
        if (!root.TryGetPropertyValue("timetables", out JsonNode? tNode) || tNode is not JsonObject timetables)
        {
            return;
        }

        foreach ((_, JsonNode? teacherTtNode) in timetables)
        {
            if (teacherTtNode is not JsonObject days)
            {
                continue;
            }

            foreach ((_, JsonNode? dayNode) in days)
            {
                if (dayNode is not JsonObject periods)
                {
                    continue;
                }

                UpdatePeriodLessons(periods["morning"], mappingDict);
                UpdatePeriodLessons(periods["afternoon"], mappingDict);
            }
        }
    }

    private static void UpdateActivitySubjectCodes(
        JsonObject root,
        Dictionary<string, string> mappingDict)
    {
        if (!root.TryGetPropertyValue("activities", out JsonNode? aNode) || aNode is not JsonArray activitiesArray)
        {
            return;
        }

        foreach (JsonNode? item in activitiesArray)
        {
            if (item is not JsonObject activityObj)
            {
                continue;
            }

            string? subject = activityObj["subject"]?.GetValue<string?>();
            string? sourceSubject = activityObj["sourceSubject"]?.GetValue<string?>()
                ?? activityObj["subjectSourceName"]?.GetValue<string?>();

            if (subject is not null && mappingDict.TryGetValue(subject.Trim(), out string? code))
            {
                activityObj["subjectCode"] = code;
            }
            else if (sourceSubject is not null && mappingDict.TryGetValue(sourceSubject.Trim(), out string? sourceCode))
            {
                activityObj["subjectCode"] = sourceCode;
            }
        }
    }

    private static void UpdatePeriodLessons(
        JsonNode? periodNode,
        IReadOnlyDictionary<string, string> mappingDict)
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

            string? subject = lesson["subject"]?.GetValue<string?>();
            if (subject is not null && mappingDict.TryGetValue(subject, out string? code))
            {
                lesson["subjectCode"] = code;
            }
        }
    }
}
