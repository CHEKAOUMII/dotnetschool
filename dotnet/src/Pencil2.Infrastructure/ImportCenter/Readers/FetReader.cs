using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.Fet;
using Pencil2.Application.ImportCenter.Ministry;
using Pencil2.Infrastructure.ImportCenter.Readers.Fet;

namespace Pencil2.Infrastructure.ImportCenter.Readers;

public sealed class FetReader : IKindImportReader
{
    private static readonly Dictionary<DayOfWeek, string> ArabicDays =
        new Dictionary<DayOfWeek, string>
        {
            [DayOfWeek.Sunday] = "الأحد",
            [DayOfWeek.Monday] = "الاثنين",
            [DayOfWeek.Tuesday] = "الثلاثاء",
            [DayOfWeek.Wednesday] = "الأربعاء",
            [DayOfWeek.Thursday] = "الخميس",
            [DayOfWeek.Friday] = "الجمعة",
            [DayOfWeek.Saturday] = "السبت",
        };

    private static readonly Regex SubgroupSuffix = new(
        @":G[0-9]+$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex SchoolCodePattern = new(
        @"^[0-9]{5}[A-Z]$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex CinShapePattern = new(
        @"^[A-Z]{1,3}[0-9]{4,6}$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public ImportKind Kind => ImportKind.FetTimetable;

    public bool CanRead(string fileName) =>
        string.Equals(Path.GetExtension(fileName), ".fet", StringComparison.OrdinalIgnoreCase)
        || string.Equals(Path.GetExtension(fileName), ".xml", StringComparison.OrdinalIgnoreCase);

    public async Task<IReadOnlyList<ImportRow>> ReadAsync(
        string path,
        ImportKind kind,
        CancellationToken ct = default)
    {
        if (kind != Kind)
        {
            throw new ArgumentException("FetReader only reads FET timetables.", nameof(kind));
        }

        ImportReadResult readResult = await ReadWithMetadataAsync(path, ct).ConfigureAwait(false);
        return readResult.Rows;
    }

    public async Task<ImportReadResult> ReadWithMetadataAsync(string path, CancellationToken ct = default)
    {
        try
        {
            return await ReadCoreAsync(path, ct).ConfigureAwait(false);
        }
        catch (FetDocumentParseException exception)
        {
            throw new ImportReadException(exception.Code, exception.Message, exception);
        }
    }

    private async Task<ImportReadResult> ReadCoreAsync(string path, CancellationToken ct)
    {
        if (!CanRead(path))
        {
            throw UnsupportedFile(path);
        }

        XDocument sourceDocument = await SafeXml.LoadAsync(path, ct).ConfigureAwait(false);
        return await ReadDocumentAsync(path, sourceDocument, ct).ConfigureAwait(false);
    }

    private static async Task<ImportReadResult> ReadDocumentAsync(
        string path,
        XDocument sourceDocument,
        CancellationToken ct)
    {
        XElement? root = sourceDocument.Root;
        if (SafeXml.HasLocalName(root, "fet"))
        {
            return await ReadFetProjectAsync(path, sourceDocument, ct).ConfigureAwait(false);
        }

        if (SafeXml.HasLocalName(root, "Teachers_Timetable"))
        {
            return BuildImportReadResult(FetDocumentParser.Parse(sourceDocument), null);
        }

        return await ReadActivitiesOrRejectAsync(path, sourceDocument, root, ct).ConfigureAwait(false);
    }

    private static async Task<ImportReadResult> ReadActivitiesOrRejectAsync(
        string path,
        XDocument sourceDocument,
        XElement? root,
        CancellationToken ct)
    {
        if (SafeXml.HasLocalName(root, "Activities_Timetable")
            && string.Equals(Path.GetExtension(path), ".xml", StringComparison.OrdinalIgnoreCase))
        {
            return await ReadActivitiesFileAsync(path, sourceDocument, ct).ConfigureAwait(false);
        }

        throw UnsupportedFile(path);
    }

    private static async Task<ImportReadResult> ReadFetProjectAsync(
        string path,
        XDocument projectDocument,
        CancellationToken ct)
    {
        FetProject project = FetDocumentParser.Parse(projectDocument);
        return AllActiveActivitiesArePlaced(project)
            ? BuildImportReadResult(project, null)
            : await ReadUnsolvedProjectAsync(path, projectDocument, project, ct).ConfigureAwait(false);
    }

    private static async Task<ImportReadResult> ReadUnsolvedProjectAsync(
        string path,
        XDocument projectDocument,
        FetProject project,
        CancellationToken ct)
    {
        LoadedDocument? companion = await FindActivitiesCompanionAsync(path, project, ct)
            .ConfigureAwait(false);
        if (companion is null)
        {
            throw new ImportReadException(
                ImportErrorCodes.FetNotSolved,
                "The FET project has unplaced activities and no matching activities companion.");
        }

        return CreateCompanionResult(projectDocument, companion);
    }

    private static ImportReadResult CreateCompanionResult(
        XDocument projectDocument,
        LoadedDocument companion)
    {
        FetProject project = FetDocumentParser.Parse(projectDocument, companion.Document);
        if (!AllActiveActivitiesArePlaced(project))
        {
            throw new ImportReadException(
                ImportErrorCodes.FetNotSolved,
                "The activities companion does not place every active FET activity.");
        }

        return BuildImportReadResult(project, companion);
    }

    private static async Task<ImportReadResult> ReadActivitiesFileAsync(
        string path,
        XDocument activitiesDocument,
        CancellationToken ct)
    {
        string? projectPath = FindFetProjectForActivities(path);
        if (projectPath is null)
        {
            throw new ImportReadException(
                ImportErrorCodes.FetCompanionMissing,
                "No matching FET project was found beside the activities file.");
        }

        return await ReadActivitiesWithProjectAsync(projectPath, activitiesDocument, ct)
            .ConfigureAwait(false);
    }

    private static async Task<ImportReadResult> ReadActivitiesWithProjectAsync(
        string projectPath,
        XDocument activitiesDocument,
        CancellationToken ct)
    {
        LoadedDocument projectDocument = await LoadStableDocumentAsync(projectPath, ct)
            .ConfigureAwait(false);
        FetProject project = ParseActivitiesProject(projectDocument, activitiesDocument);
        return BuildImportReadResult(project, projectDocument);
    }

    private static FetProject ParseActivitiesProject(
        LoadedDocument projectDocument,
        XDocument activitiesDocument)
    {
        if (!SafeXml.HasLocalName(projectDocument.Document.Root, "fet"))
        {
            throw CompanionMismatch("The activities file's companion is not a FET project.");
        }

        FetProject project = FetDocumentParser.Parse(projectDocument.Document, activitiesDocument);
        if (!AllActiveActivitiesArePlaced(project))
        {
            throw new ImportReadException(
                ImportErrorCodes.FetNotSolved,
                "The activities file does not place every active FET activity.");
        }

        return project;
    }

    private static async Task<LoadedDocument?> FindActivitiesCompanionAsync(
        string projectPath,
        FetProject project,
        CancellationToken ct)
    {
        LoadedDocument? preferred = await FindPreferredActivitiesCompanionAsync(projectPath, ct)
            .ConfigureAwait(false);
        if (preferred is not null)
        {
            return preferred;
        }

        return await FindIdMatchedActivitiesCompanionAsync(projectPath, project, ct).ConfigureAwait(false);
    }

    private static async Task<LoadedDocument?> FindPreferredActivitiesCompanionAsync(
        string projectPath,
        CancellationToken ct)
    {
        foreach (string candidatePath in PreferredActivitiesPaths(projectPath))
        {
            if (File.Exists(candidatePath))
            {
                return await LoadStableDocumentAsync(candidatePath, ct).ConfigureAwait(false);
            }
        }

        return null;
    }

    private static async Task<LoadedDocument?> FindIdMatchedActivitiesCompanionAsync(
        string projectPath,
        FetProject project,
        CancellationToken ct)
    {
        string[] matchingPaths = await FindMatchingActivitiesPathsAsync(
            projectPath, project.Activities.Select(activity => activity.Id).ToHashSet(StringComparer.Ordinal), ct)
            .ConfigureAwait(false);
        if (matchingPaths.Length > 1)
        {
            throw CompanionMismatch("More than one activities companion matches this FET project.");
        }

        return matchingPaths.Length == 0
            ? null
            : await LoadStableDocumentAsync(matchingPaths[0], ct).ConfigureAwait(false);
    }

    private static async Task<string[]> FindMatchingActivitiesPathsAsync(
        string projectPath,
        IReadOnlySet<string> activityIds,
        CancellationToken ct)
    {
        string directory = Path.GetDirectoryName(Path.GetFullPath(projectPath))!;
        var matches = new List<string>();
        foreach (string candidatePath in Directory.EnumerateFiles(directory)
                     .Where(IsActivitiesFile)
                     .Order(StringComparer.OrdinalIgnoreCase))
        {
            if (await HasOnlyKnownActivityIdsAsync(candidatePath, activityIds, ct).ConfigureAwait(false))
            {
                matches.Add(candidatePath);
            }
        }

        return matches.ToArray();
    }

    private static async Task<bool> HasOnlyKnownActivityIdsAsync(
        string path,
        IReadOnlySet<string> projectActivityIds,
        CancellationToken ct)
    {
        try
        {
            XDocument document = await SafeXml.LoadAsync(path, ct).ConfigureAwait(false);
            string[] ids = ReadCompanionActivityIds(document);
            return ids.Length > 0 && ids.All(projectActivityIds.Contains);
        }
        catch (Exception exception) when (IsUnreadableCandidate(exception))
        {
            return false;
        }
    }

    private static string[] ReadCompanionActivityIds(XDocument document)
    {
        XElement? root = document.Root;
        if (!SafeXml.HasLocalName(root, "Activities_Timetable"))
        {
            return Array.Empty<string>();
        }

        return root!.Elements()
            .Where(element => SafeXml.HasLocalName(element, "Activity"))
            .Select(activity => ChildValue(activity, "Id") ?? string.Empty)
            .ToArray();
    }

    private static bool IsUnreadableCandidate(Exception exception) =>
        exception is IOException
            or InvalidDataException
            or UnauthorizedAccessException
            or ImportTemplateException
            or ArgumentException
            or NotSupportedException;

    private static IEnumerable<string> PreferredActivitiesPaths(string projectPath)
    {
        string directory = Path.GetDirectoryName(Path.GetFullPath(projectPath))!;
        string stem = Path.GetFileNameWithoutExtension(projectPath);
        yield return Path.Combine(directory, $"{stem}_activities.xml");

        const string outputSuffix = "_data_and_timetable";
        if (stem.EndsWith(outputSuffix, StringComparison.OrdinalIgnoreCase))
        {
            string prefix = stem[..^outputSuffix.Length];
            yield return Path.Combine(directory, $"{prefix}_activities.xml");
        }
    }

    private static string? FindFetProjectForActivities(string activitiesPath)
    {
        string directory = Path.GetDirectoryName(Path.GetFullPath(activitiesPath))!;
        string preferredPath = PreferredFetProjectPath(activitiesPath, directory);
        return File.Exists(preferredPath) ? preferredPath : FindOnlyFetProject(directory);
    }

    private static string PreferredFetProjectPath(string activitiesPath, string directory)
    {
        string stem = Path.GetFileNameWithoutExtension(activitiesPath);
        const string activitiesSuffix = "_activities";
        string prefix = stem.EndsWith(activitiesSuffix, StringComparison.OrdinalIgnoreCase)
            ? stem[..^activitiesSuffix.Length]
            : stem;
        return Path.Combine(directory, $"{prefix}_data_and_timetable.fet");
    }

    private static string? FindOnlyFetProject(string directory)
    {
        string[] projects = Directory.EnumerateFiles(directory)
            .Where(candidate => string.Equals(
                Path.GetExtension(candidate), ".fet", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return projects.Length == 1 ? projects[0] : null;
    }

    private static async Task<LoadedDocument> LoadStableDocumentAsync(string path, CancellationToken ct)
    {
        string initialHash = await ComputeSha256Async(path, ct).ConfigureAwait(false);
        XDocument document = await SafeXml.LoadAsync(path, ct).ConfigureAwait(false);
        string finalHash = await ComputeSha256Async(path, ct).ConfigureAwait(false);
        if (!string.Equals(initialHash, finalHash, StringComparison.OrdinalIgnoreCase))
        {
            throw CompanionMismatch("The companion changed while it was being read.");
        }

        return new LoadedDocument(Path.GetFullPath(path), document, finalHash);
    }

    private static async Task<string> ComputeSha256Async(string path, CancellationToken ct)
    {
        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (stream.Length > SafeXml.MaximumFileSizeBytes)
        {
            throw new InvalidDataException("The companion exceeds the XML import size limit.");
        }

        byte[] hash = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash);
    }

    private static bool AllActiveActivitiesArePlaced(FetProject project) =>
        project.Activities
            .Where(activity => activity.Active)
            .All(activity => project.Placements.ContainsKey(activity.Id));

    private static ImportReadResult BuildImportReadResult(FetProject project, LoadedDocument? companion)
    {
        List<ImportRow> rows = CreateRows(project);
        return new ImportReadResult(rows, CreateMetadata(project, rows.Count, companion));
    }

    private static List<ImportRow> CreateRows(FetProject project)
    {
        Dictionary<string, List<FetClassInfo>> classIndex = CreateClassIndex(project);
        List<FetTimetableSlot> slots = project.Slots.ToList();
        slots.AddRange(CreateTeacherlessSlots(project));

        var rows = new List<ImportRow>(slots.Count);
        for (int index = 0; index < slots.Count; index++)
        {
            rows.Add(CreateRow(index + 1, slots[index], classIndex));
        }

        return rows;
    }

    private static IEnumerable<FetTimetableSlot> CreateTeacherlessSlots(FetProject project)
    {
        return project.Activities
            .Where(activity => activity.Active && activity.Teachers.Count == 0)
            .SelectMany(activity => CreateTeacherlessActivitySlots(project, activity));
    }

    private static IEnumerable<FetTimetableSlot> CreateTeacherlessActivitySlots(
        FetProject project,
        FetActivity activity)
    {
        if (!project.Placements.TryGetValue(activity.Id, out FetPlacement? placement))
        {
            yield break;
        }

        FetDay day = project.Days.First(candidate =>
            string.Equals(candidate.Name, placement.Day, StringComparison.OrdinalIgnoreCase));
        int startHour = FindHourIndex(project.Hours, placement.Hour);
        for (int hour = startHour; hour < startHour + activity.Duration; hour++)
        {
            yield return CreateTeacherlessSlot(project, activity, placement, day, hour);
        }
    }

    private static FetTimetableSlot CreateTeacherlessSlot(
        FetProject project,
        FetActivity activity,
        FetPlacement placement,
        FetDay day,
        int hour) =>
        new()
        {
            ActivityId = activity.Id,
            Day = day.RealDay,
            Period = FetDayMap.GetPeriod(day, project.Mode, hour),
            SlotKey = FetDayMap.GetSlotKey(project.Mode, hour),
            Subject = activity.Subject,
            Tag = activity.Tag,
            Students = activity.Students,
            Room = placement.Room,
        };

    private static int FindHourIndex(IReadOnlyList<string> hours, string hour) =>
        Enumerable.Range(1, hours.Count)
            .First(index => string.Equals(hours[index - 1], hour, StringComparison.OrdinalIgnoreCase));

    private static ImportRow CreateRow(
        int rowNumber,
        FetTimetableSlot slot,
        IReadOnlyDictionary<string, List<FetClassInfo>> classIndex)
    {
        List<string> studentSets = slot.Students
            .Select(student => student.Trim())
            .Where(student => student.Length > 0)
            .ToList();
        string firstStudentSet = studentSets.Count == 0 ? string.Empty : studentSets[0];
        string baseClass = SubgroupSuffix.Replace(firstStudentSet, string.Empty);
        List<FetCycleClassification> classifications = studentSets
            .Select(studentSet => ClassifyStudentSet(studentSet, classIndex))
            .ToList();
        return new ImportRow(
            rowNumber,
            CreateRowValues(slot, studentSets, firstStudentSet, baseClass, classifications));
    }

    private static Dictionary<string, string?> CreateRowValues(
        FetTimetableSlot slot,
        IReadOnlyList<string> studentSets,
        string firstStudentSet,
        string baseClass,
        IReadOnlyList<FetCycleClassification> classifications)
    {
        string[] cycleTokens = classifications.Select(ClassCycleToken).ToArray();
        string cycleStatus = RowCycleStatus(classifications);
        return new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["teacher_raw"] = slot.Teacher, ["day_ar"] = ArabicDays[slot.Day],
            ["period"] = slot.Period == FetDayPeriod.Morning ? "morning" : "afternoon",
            ["slot_key"] = slot.SlotKey, ["subject_raw"] = slot.Subject,
            ["subject"] = MinistryDisciplines.GetLabels(slot.Subject)?.Arabic ?? slot.Subject,
            ["students"] = firstStudentSet,
            ["students_all"] = string.Join(" + ", studentSets),
            ["student_sets"] = string.Join('\u001f', studentSets),
            ["class"] = baseClass,
            ["class_cycle"] = LegacyClassCycle(classifications, cycleStatus),
            ["class_cycles"] = string.Join(" + ", cycleTokens),
            ["class_cycle_status"] = cycleStatus,
            ["room"] = slot.Room, ["activity_id"] = slot.ActivityId, ["tag"] = slot.Tag,
        };
    }

    // `class_cycles` is aligned with `students_all`, one explicit token per
    // student set: a cycle code when known, otherwise `unknown`/`conflict`.
    // `class_cycle` keeps the legacy single-code contract: the sole known
    // cycle (also for a partially known slot), empty when unknown/conflicting.
    private static string ClassCycleToken(FetCycleClassification classification) =>
        classification.Status switch
        {
            FetCycleClassificationStatus.Known => classification.CycleCode!,
            FetCycleClassificationStatus.Conflict => "conflict",
            _ => "unknown",
        };

    private static string RowCycleStatus(IReadOnlyList<FetCycleClassification> classifications)
    {
        List<string> knownCycles = DistinctKnownCycles(classifications);
        if (classifications.Any(classification => classification.IsConflict) || knownCycles.Count > 1)
        {
            return "conflict";
        }

        if (classifications.Count == 0 || classifications.All(classification => classification.IsUnknown))
        {
            return "unknown";
        }

        return classifications.Any(classification => classification.IsUnknown) ? "partial" : "known";
    }

    private static string LegacyClassCycle(
        IReadOnlyList<FetCycleClassification> classifications,
        string cycleStatus)
    {
        if (string.Equals(cycleStatus, "conflict", StringComparison.Ordinal))
        {
            return string.Empty;
        }

        List<string> knownCycles = DistinctKnownCycles(classifications);
        return knownCycles.Count == 1 ? knownCycles[0] : string.Empty;
    }

    private static List<string> DistinctKnownCycles(
        IEnumerable<FetCycleClassification> classifications)
    {
        var cycles = new List<string>();
        foreach (FetCycleClassification classification in classifications)
        {
            if (classification.IsKnown
                && !cycles.Contains(classification.CycleCode!, StringComparer.OrdinalIgnoreCase))
            {
                cycles.Add(classification.CycleCode!);
            }
        }

        return cycles;
    }

    private static FetCycleClassification ClassifyStudentSet(
        string studentSet,
        IReadOnlyDictionary<string, List<FetClassInfo>> classIndex)
    {
        // Preserve every year association of this alias/subgroup: the exact
        // label and its `:G#`-stripped base can each belong to several years.
        var candidates = new List<FetClassInfo>();
        AddClassCandidates(candidates, classIndex, studentSet);
        string baseClass = SubgroupSuffix.Replace(studentSet, string.Empty);
        if (!string.Equals(baseClass, studentSet, StringComparison.OrdinalIgnoreCase))
        {
            AddClassCandidates(candidates, classIndex, baseClass);
        }

        if (candidates.Count == 0)
        {
            return FetCycleClassifier.ClassifyDetailed(studentSet, baseClass);
        }

        List<FetCycleClassification> results = candidates
            .Select(candidate => FetCycleClassifier.ClassifyDetailed(candidate.YearName, candidate.GroupName))
            .ToList();
        List<string> knownCycles = DistinctKnownCycles(results);
        bool hasConflict = results.Any(result => result.IsConflict);
        if (hasConflict || knownCycles.Count > 1)
        {
            var signals = new List<string>();
            foreach (FetCycleClassification result in results)
            {
                foreach (string signal in result.SignalCycles ?? [])
                {
                    if (!signals.Contains(signal, StringComparer.OrdinalIgnoreCase))
                    {
                        signals.Add(signal);
                    }
                }
            }

            return FetCycleClassification.Conflict([.. signals]);
        }

        return knownCycles.Count == 1
            ? FetCycleClassification.Known(knownCycles[0])
            : FetCycleClassifier.ClassifyDetailed(studentSet, baseClass);
    }

    private static void AddClassCandidates(
        List<FetClassInfo> candidates,
        IReadOnlyDictionary<string, List<FetClassInfo>> classIndex,
        string label)
    {
        if (!classIndex.TryGetValue(label, out List<FetClassInfo>? matches))
        {
            return;
        }

        foreach (FetClassInfo candidate in matches)
        {
            bool alreadyPresent = candidates.Any(existing =>
                string.Equals(existing.YearName, candidate.YearName, StringComparison.OrdinalIgnoreCase)
                && string.Equals(existing.GroupName, candidate.GroupName, StringComparison.OrdinalIgnoreCase));
            if (!alreadyPresent)
            {
                candidates.Add(candidate);
            }
        }
    }

    private static Dictionary<string, List<FetClassInfo>> CreateClassIndex(FetProject project)
    {
        var classes = new Dictionary<string, List<FetClassInfo>>(StringComparer.OrdinalIgnoreCase);
        foreach (FetYear year in project.Years)
        {
            // Massar activities can target the year itself rather than a group.
            AddClassCandidate(classes, year.Name, new FetClassInfo(year.Name, year.Name));
            foreach (FetGroup group in year.Groups)
            {
                var classInfo = new FetClassInfo(year.Name, group.Name);
                AddClassCandidate(classes, group.Name, classInfo);
                foreach (string subgroup in group.Subgroups)
                {
                    AddClassCandidate(classes, subgroup, classInfo);
                }
            }
        }

        return classes;
    }

    private static void AddClassCandidate(
        Dictionary<string, List<FetClassInfo>> classes,
        string label,
        FetClassInfo classInfo)
    {
        if (string.IsNullOrWhiteSpace(label))
        {
            return;
        }

        if (!classes.TryGetValue(label, out List<FetClassInfo>? candidates))
        {
            candidates = [];
            classes[label] = candidates;
        }

        bool alreadyPresent = candidates.Any(existing =>
            string.Equals(existing.YearName, classInfo.YearName, StringComparison.OrdinalIgnoreCase)
            && string.Equals(existing.GroupName, classInfo.GroupName, StringComparison.OrdinalIgnoreCase));
        if (!alreadyPresent)
        {
            candidates.Add(classInfo);
        }
    }

    private static Dictionary<string, string?> CreateMetadata(
        FetProject project,
        int slotCount,
        LoadedDocument? companion)
    {
        Dictionary<string, string?> metadata = CreateBaseMetadata(project, slotCount);
        if (companion is not null)
        {
            metadata["companion_path"] = companion.Path;
            metadata["companion_sha256"] = companion.Sha256;
        }

        return metadata;
    }

    private static Dictionary<string, string?> CreateBaseMetadata(FetProject project, int slotCount)
    {
        string comments = project.Comments.Trim();
        string? schoolCode = SchoolCodePattern.IsMatch(comments) ? comments : null;
        return new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["format"] = project.Format,
            ["fet_version"] = project.Version,
            ["mode"] = project.Mode,
            ["institution_name"] = project.InstitutionName,
            ["school_code"] = schoolCode,
            ["teachers"] = FormatCount(project.Teachers.Count),
            ["activities_active"] = FormatCount(project.Activities.Count(activity => activity.Active)),
            ["placed"] = FormatCount(project.Placements.Count),
            ["slots"] = FormatCount(slotCount),
            ["source_kind"] = IsMassarProject(project) ? "massar" : "fet",
        };
    }

    private static bool IsMassarProject(FetProject project) =>
        project.Version.EndsWith("-morocco", StringComparison.OrdinalIgnoreCase)
        || project.Teachers.Any(IsCinShapedTeacher);

    private static bool IsCinShapedTeacher(string teacher)
    {
        string compact = new(ImportNormalizer.ToLatinDigits(teacher)
            .Where(character => !char.IsWhiteSpace(character))
            .ToArray());
        return CinShapePattern.IsMatch(compact);
    }

    private static string FormatCount(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string? ChildValue(XElement element, string childName) =>
        element.Elements()
            .FirstOrDefault(child => SafeXml.HasLocalName(child, childName))
            ?.Value.Trim();

    private static bool IsActivitiesFile(string path) =>
        Path.GetFileName(path).EndsWith("_activities.xml", StringComparison.OrdinalIgnoreCase);

    private static ImportReadException UnsupportedFile(string path) =>
        new(ImportErrorCodes.FetUnsupportedFile, $"'{Path.GetFileName(path)}' is not a supported FET file.");

    private static ImportReadException CompanionMismatch(string message) =>
        new(ImportErrorCodes.FetCompanionMismatch, message);

    private sealed record FetClassInfo(string YearName, string GroupName);

    private sealed record LoadedDocument(string Path, XDocument Document, string Sha256);
}
