using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Pencil2.Application.ImportCenter.Fet;

internal sealed record FetSavedTeacherMetadata(
    string SourceName,
    string MatchStatus,
    int? TeacherId,
    IReadOnlyList<int> CandidateTeacherIds);

internal sealed record FetSlotContext(IReadOnlyList<string> Subjects, IReadOnlyList<string> Classes);

/// <summary>
/// The saved FET timetable document in memory: parsing, validation, slot
/// reading, and resolved-teacher patching. Owns no store, authorization,
/// transaction, or audit dependency; callers fetch the row, decide the
/// destination, and persist <see cref="ToJsonString"/> inside their own
/// unit of work and audit call. Unknown JSON fields survive patching
/// because patching only rewrites the known teacher fields in place.
/// </summary>
internal sealed class FetSavedDocument
{
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };
    private static readonly Regex SubgroupSuffix = new(
        @":G\d+$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private readonly JsonObject _teacherMetadataByKey;
    private readonly JsonArray _unresolvedKeys;
    private readonly HashSet<string> _unresolvedKeySet;
    private readonly Dictionary<string, JsonObject> _teachersByKey;

    private FetSavedDocument(
        JsonObject root,
        JsonObject teacherMetadataByKey,
        JsonArray unresolvedKeys,
        Dictionary<string, JsonObject> teachersByKey,
        Dictionary<string, FetSavedTeacherMetadata> metadataByKey,
        IReadOnlyList<string> unresolvedTeacherKeys,
        HashSet<string> unresolvedKeySet,
        int revision,
        string generationId,
        string? policyJson)
    {
        Root = root;
        _teacherMetadataByKey = teacherMetadataByKey;
        _unresolvedKeys = unresolvedKeys;
        _teachersByKey = teachersByKey;
        MetadataByKey = metadataByKey;
        UnresolvedTeacherKeys = unresolvedTeacherKeys;
        _unresolvedKeySet = unresolvedKeySet;
        Revision = revision;
        GenerationId = generationId;
        PolicyJson = policyJson;
    }

    internal JsonObject Root { get; }
    // These snapshots describe the document before patching, for review and audit.
    internal IReadOnlyDictionary<string, FetSavedTeacherMetadata> MetadataByKey { get; }
    internal IReadOnlyList<string> UnresolvedTeacherKeys { get; }
    // Only the document can remove a key alongside its corresponding JSON entry.
    internal IReadOnlySet<string> UnresolvedKeySet => _unresolvedKeySet;
    internal int Revision { get; }
    internal string GenerationId { get; }
    internal string? PolicyJson { get; }

    internal static FetSavedDocument ParseAndValidate(
        string json, int revision = 1, string generationId = "", string? policyJson = null)
    {
        JsonObject root = ParseObject(json);
        JsonObject metadataByKey = RequireObjectProperty(root, "teacherMetaByKey");
        _ = RequireObjectProperty(root, "timetables");
        JsonArray teacherArray = RequireArrayProperty(root, "teachers");
        JsonArray unresolvedArray = RequireArrayProperty(root, "unresolvedTeacherKeys");
        Dictionary<string, JsonObject> teachersByKey = IndexTeacherArray(teacherArray);
        Dictionary<string, FetSavedTeacherMetadata> metadata = ReadTeacherMetadataMap(metadataByKey);
        EnsureTeacherEntriesMatch(metadata, teachersByKey);
        List<string> unresolvedKeys = ReadUniqueStringArray(unresolvedArray, "unresolvedTeacherKeys");
        HashSet<string> unresolvedKeySet = unresolvedKeys.ToHashSet(StringComparer.Ordinal);
        ValidateUnresolvedTeacherKeys(root, unresolvedKeys, metadata, teachersByKey);
        return new FetSavedDocument(
            root,
            metadataByKey,
            unresolvedArray,
            teachersByKey,
            metadata,
            unresolvedKeys,
            unresolvedKeySet,
            revision,
            generationId,
            policyJson);
    }

    internal string ToJsonString() => Root.ToJsonString(JsonOptions);

    internal void PatchResolvedTeacher(string key, string sourceName, int teacherId, string teacherFullName)
    {
        PatchTeacherMetadata(
            RequireObjectEntry(_teacherMetadataByKey, key), key, sourceName, teacherId, teacherFullName);
        if (!_teachersByKey.TryGetValue(key, out JsonObject? teacherMetadata))
        {
            throw new InvalidDataException($"The saved FET teachers array has no entry for '{key}'.");
        }

        PatchTeacherMetadata(teacherMetadata, key, sourceName, teacherId, teacherFullName);
        if (UnresolvedKeySet.Contains(key))
        {
            RemoveUnresolvedKey(key);
        }
    }

    internal FetSlotContext ReadSlotContext(string key)
    {
        var context = new SlotContextBuilder();
        JsonObject timetable = RequireObjectEntry(Root, "timetables", key);
        ReadDays(timetable, context);
        return context.Build();
    }

    private static void PatchTeacherMetadata(
        JsonObject metadata, string key, string sourceName, int teacherId, string teacherFullName)
    {
        metadata["key"] = key;
        metadata["name"] = key;
        metadata["displayName"] = teacherFullName;
        metadata["sourceName"] = sourceName;
        metadata["sourceDisplayName"] = sourceName.Replace('_', ' ');
        metadata["teacherId"] = teacherId;
        metadata["teacherName"] = teacherFullName;
        metadata["matchStatus"] = "manual";
        metadata["candidateTeacherIds"] = new JsonArray(JsonValue.Create(teacherId));
    }

    private void RemoveUnresolvedKey(string key)
    {
        for (int index = 0; index < _unresolvedKeys.Count; index++)
        {
            if (ReadRequiredStringNode(_unresolvedKeys[index], "unresolvedTeacherKeys") == key)
            {
                _unresolvedKeys.RemoveAt(index);
                _unresolvedKeySet.Remove(key);
                return;
            }
        }

        throw new InvalidDataException($"The saved FET unresolved-teacher array has no entry for '{key}'.");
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

    private static Dictionary<string, FetSavedTeacherMetadata> ReadTeacherMetadataMap(JsonObject metadataByKey)
    {
        var metadata = new Dictionary<string, FetSavedTeacherMetadata>(StringComparer.Ordinal);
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

    private static FetSavedTeacherMetadata ReadSavedTeacherMetadata(string key, JsonObject metadata)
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
        return new FetSavedTeacherMetadata(sourceName, matchStatus, teacherId, candidateTeacherIds);
    }

    private static int? ReadNullableTeacherId(JsonObject metadata)
    {
        if (!metadata.TryGetPropertyValue("teacherId", out JsonNode? node) || node is null)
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
        Dictionary<string, FetSavedTeacherMetadata> metadata,
        Dictionary<string, JsonObject> teachers)
    {
        if (metadata.Count != teachers.Count || metadata.Keys.Any(key => !teachers.ContainsKey(key)))
        {
            throw new InvalidDataException("Saved FET teacher metadata does not match the teachers array.");
        }

        foreach ((string key, FetSavedTeacherMetadata storedMetadata) in metadata)
        {
            FetSavedTeacherMetadata arrayMetadata = ReadSavedTeacherMetadata(key, teachers[key]);
            if (!AreMetadataEquivalent(storedMetadata, arrayMetadata))
            {
                throw new InvalidDataException($"Saved FET teacher metadata for '{key}' is inconsistent.");
            }
        }
    }

    private static bool AreMetadataEquivalent(
        FetSavedTeacherMetadata first,
        FetSavedTeacherMetadata second) =>
        string.Equals(first.SourceName, second.SourceName, StringComparison.Ordinal)
        && string.Equals(first.MatchStatus, second.MatchStatus, StringComparison.Ordinal)
        && first.TeacherId == second.TeacherId
        && first.CandidateTeacherIds.SequenceEqual(second.CandidateTeacherIds);

    private static void ValidateUnresolvedTeacherKeys(
        JsonObject root,
        IReadOnlyList<string> unresolvedKeys,
        Dictionary<string, FetSavedTeacherMetadata> metadata,
        Dictionary<string, JsonObject> teachers)
    {
        foreach (string key in unresolvedKeys)
        {
            if (!metadata.TryGetValue(key, out FetSavedTeacherMetadata? entry)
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

        public FetSlotContext Build() => new(_subjects.ToArray(), _classes.ToArray());
    }
}
