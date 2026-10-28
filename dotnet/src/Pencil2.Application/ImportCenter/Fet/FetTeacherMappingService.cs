using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.Grades;
using Pencil2.Application.Staff;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;

namespace Pencil2.Application.ImportCenter.Fet;

public sealed record FetTeacherCandidate(
    int TeacherId,
    string FullName,
    string? Subject,
    string Group,
    string? GroupSubject);

public sealed record FetUnresolvedTeacher(
    string Key,
    string SourceName,
    string MatchStatus,
    IReadOnlyList<string> Subjects,
    IReadOnlyList<string> Classes,
    IReadOnlyList<FetTeacherCandidate> Candidates);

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

    private sealed record MappingDestination(string SchoolYear, string CycleCode, long ActorUserId);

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
        HashSet<string> UnresolvedKeySet);

    private sealed record PendingTeacherMapping(string Key, string SourceName, Teacher Teacher);

    private sealed record SlotContext(IReadOnlyList<string> Subjects, IReadOnlyList<string> Classes);

    public FetTeacherMappingService(
        ITeacherImportStore teacherStore,
        ITimetableDataStore timetableStore,
        ISchoolYearProvider schoolYearProvider,
        IActorProvider actorProvider,
        IUnitOfWork unitOfWork,
        IImportLifecycleAuditSink auditSink)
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
    }

    public async Task<IReadOnlyList<FetUnresolvedTeacher>> GetUnresolvedAsync(
        CancellationToken ct = default)
    {
        MappingDestination? destination = await GetReadableDestinationAsync(ct).ConfigureAwait(false);
        if (destination is null)
        {
            return [];
        }

        TimetableDataRow? timetable = await _timetableStore
            .GetAsync(destination.SchoolYear, destination.CycleCode, ct)
            .ConfigureAwait(false);
        if (timetable is null)
        {
            return [];
        }

        SavedFetDocument savedDocument = ValidateSavedDocument(ParseObject(timetable.DataJson));
        if (savedDocument.UnresolvedTeacherKeys.Count == 0)
        {
            return [];
        }

        TeacherDirectory directory = await LoadTeacherDirectoryAsync(destination.SchoolYear, ct)
            .ConfigureAwait(false);
        return BuildUnresolvedTeachers(savedDocument, directory);
    }

    public async Task SaveAsync(
        IReadOnlyList<(string Key, int TeacherId)> mappings,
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
        return year.Length == 0
            ? null
            : new MappingDestination(year, cycle, actor.UserId);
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
            throw new InvalidOperationException("No active school year is available for FET teacher mapping.");
        }

        return new MappingDestination(year, cycle, actor.UserId);
    }

    private static void ValidateMappings(IReadOnlyList<(string Key, int TeacherId)> mappings)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach ((string key, int teacherId) in mappings)
        {
            string normalizedKey = key?.Trim() ?? string.Empty;
            if (normalizedKey.Length == 0 || teacherId <= 0 || !keys.Add(normalizedKey))
            {
                throw new ArgumentException(
                    "Mappings must contain unique keys and positive teacher ids.",
                    nameof(mappings));
            }
        }
    }

    private async Task SaveMappingsWithinUnitOfWorkAsync(
        IReadOnlyList<(string Key, int TeacherId)> mappings,
        MappingDestination destination,
        CancellationToken ct)
    {
        SavedFetDocument document = await LoadSavedDocumentAsync(destination, ct).ConfigureAwait(false);
        TeacherDirectory directory = await LoadTeacherDirectoryAsync(destination.SchoolYear, ct)
            .ConfigureAwait(false);
        List<PendingTeacherMapping> pending = BuildPendingMappings(
            mappings,
            document,
            directory,
            destination.SchoolYear);

        await ApplyMappingsAsync(pending, document, destination, ct).ConfigureAwait(false);
        await SaveDocumentAndAuditAsync(document, pending.Count, destination, ct).ConfigureAwait(false);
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

        return ValidateSavedDocument(ParseObject(timetable.DataJson));
    }

    private async Task<TeacherDirectory> LoadTeacherDirectoryAsync(string schoolYear, CancellationToken ct)
    {
        IReadOnlyList<Teacher> teachers = await _teacherStore
            .ListByYearAsync(schoolYear, ct)
            .ConfigureAwait(false);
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
        TeacherDirectory directory)
    {
        var unresolved = new List<FetUnresolvedTeacher>(document.UnresolvedTeacherKeys.Count);
        foreach (string key in document.UnresolvedTeacherKeys)
        {
            unresolved.Add(BuildUnresolvedTeacher(key, document, directory));
        }

        return unresolved;
    }

    private static FetUnresolvedTeacher BuildUnresolvedTeacher(
        string key,
        SavedFetDocument document,
        TeacherDirectory directory)
    {
        SavedTeacherMetadata metadata = document.MetadataByKey[key];
        SlotContext slots = ReadSlotContext(document.Root, key);
        FetTeacherResolution resolution = FetTeacherResolver.Resolve(
            metadata.SourceName,
            directory.Teachers,
            directory.Aliases);
        List<FetTeacherCandidate> candidates = BuildCandidates(metadata, slots, resolution, directory);
        return new FetUnresolvedTeacher(
            key,
            metadata.SourceName,
            metadata.MatchStatus,
            slots.Subjects,
            slots.Classes,
            candidates);
    }

    private static List<FetTeacherCandidate> BuildCandidates(
        SavedTeacherMetadata metadata,
        SlotContext slots,
        FetTeacherResolution resolution,
        TeacherDirectory directory)
    {
        var candidates = new CandidateBuilder(directory);
        candidates.AddAutomatic(resolution.CandidateTeacherIds.Concat(metadata.CandidateTeacherIds));

        bool restrictToCinless = HasUnmatchedCin(metadata.SourceName, directory.Teachers);
        if (restrictToCinless)
        {
            candidates.AddSameSubject(slots.Subjects, onlyCinless: true);
        }

        candidates.AddSameSubject(slots.Subjects, onlyCinless: false);
        candidates.AddRemaining();

        return candidates.Items;
    }

    private static bool HasUnmatchedCin(string sourceName, IReadOnlyList<Teacher> teachers)
    {
        string? sourceCode = TeacherCode.TryNormalizeCin(sourceName);
        return sourceCode is not null
            && !teachers.Any(teacher =>
                string.Equals(TeacherCode.TryNormalizeCin(teacher.Cin), sourceCode, StringComparison.Ordinal));
    }

    private static FetTeacherCandidate ToCandidate(Teacher teacher, string group, string? groupSubject) =>
        new(teacher.Id, teacher.FullName, SubjectLabel(teacher), group, groupSubject);

    private static string? SubjectLabel(Teacher teacher) =>
        string.IsNullOrWhiteSpace(teacher.SpecialtySubject)
            ? NonEmpty(teacher.Subject)
            : NonEmpty(teacher.SpecialtySubject);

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

    private sealed class CandidateBuilder(TeacherDirectory directory)
    {
        private readonly HashSet<int> _included = [];
        public List<FetTeacherCandidate> Items { get; } = [];

        public void AddAutomatic(IEnumerable<int> teacherIds)
        {
            foreach (int teacherId in teacherIds.Distinct().Order())
            {
                if (directory.ById.TryGetValue(teacherId, out Teacher? teacher) && _included.Add(teacherId))
                {
                    Items.Add(ToCandidate(teacher, "automatic", null));
                }
            }
        }

        public void AddSameSubject(IReadOnlyList<string> slotSubjects, bool onlyCinless)
        {
            string[] normalizedSubjects = slotSubjects
                .Select(SubjectAveraging.NormalizeSubjectName)
                .Where(subject => subject.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            IEnumerable<(Teacher Teacher, string Subject)> matches = directory.Teachers
                .Where(teacher => !_included.Contains(teacher.Id))
                .Where(teacher => !onlyCinless || string.IsNullOrWhiteSpace(teacher.Cin))
                .Select(teacher => (Teacher: teacher, Subject: SubjectLabel(teacher)))
                .Where(candidate => candidate.Subject is not null
                    && normalizedSubjects.Contains(
                        SubjectAveraging.NormalizeSubjectName(candidate.Subject),
                        StringComparer.OrdinalIgnoreCase))
                .Select(candidate => (candidate.Teacher, Subject: candidate.Subject!))
                .OrderBy(candidate => candidate.Subject, StringComparer.OrdinalIgnoreCase)
                .ThenBy(candidate => candidate.Teacher.FullName, StringComparer.Ordinal);

            foreach ((Teacher teacher, string subject) in matches)
            {
                if (_included.Add(teacher.Id))
                {
                    Items.Add(ToCandidate(teacher, "same-subject", subject));
                }
            }
        }

        public void AddRemaining()
        {
            foreach (Teacher teacher in directory.Teachers
                .Where(teacher => _included.Add(teacher.Id))
                .OrderBy(teacher => SubjectLabel(teacher) ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .ThenBy(teacher => teacher.FullName, StringComparer.Ordinal))
            {
                Items.Add(ToCandidate(teacher, "subject", SubjectLabel(teacher)));
            }
        }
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
        string schoolYear)
    {
        var pending = new List<PendingTeacherMapping>(mappings.Count);
        foreach ((string key, int teacherId) in mappings)
        {
            pending.Add(CreatePendingMapping((key, teacherId), document, directory, schoolYear));
        }

        return pending;
    }

    private static PendingTeacherMapping CreatePendingMapping(
        (string Key, int TeacherId) mapping,
        SavedFetDocument document,
        TeacherDirectory directory,
        string schoolYear)
    {
        string key = mapping.Key.Trim();
        SavedTeacherMetadata metadata = GetUnresolvedMetadata(key, document);
        Teacher teacher = GetTeacherForSchoolYear(mapping.TeacherId, schoolYear, directory);
        var pending = new PendingTeacherMapping(key, metadata.SourceName, teacher);
        EnsureAliasAvailable(pending, schoolYear, directory);
        return pending;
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
        TeacherDirectory directory)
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
            await _teacherStore.UpsertAliasAsync(
                mapping.Teacher.Id,
                destination.SchoolYear,
                mapping.SourceName,
                ManualAliasSource,
                ct).ConfigureAwait(false);
            PatchTeacherMetadata(RequireObjectEntry(
                document.TeacherMetadataByKey,
                mapping.Key), mapping);
            PatchTeacherArray(document, mapping);
            RemoveUnresolvedKey(document, mapping.Key);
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
            ct).ConfigureAwait(false);
        await _auditSink.RecordFetTeacherMappingsSavedAsync(
            mappingCount,
            destination.SchoolYear,
            destination.CycleCode,
            destination.ActorUserId,
            ct).ConfigureAwait(false);
    }

    private static string? NonEmpty(string? value)
    {
        string text = value?.Trim() ?? string.Empty;
        return text.Length == 0 ? null : text;
    }
}
