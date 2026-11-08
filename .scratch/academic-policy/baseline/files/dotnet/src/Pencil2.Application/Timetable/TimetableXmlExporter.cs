using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Pencil2.Application.Timetable;

public enum TimetableXmlDayNamingStyle
{
    ArabicSuffix,
    FrenchSuffix,
}

public sealed record TimetableXmlExportOptions(
    TimetableXmlDayNamingStyle DayNamingStyle = TimetableXmlDayNamingStyle.ArabicSuffix,
    bool IncludeSunday = false,
    bool Indent = true);

/// <summary>
/// Exports timetable drafts to the FET-compatible Teachers_Timetable XML format.
/// Preserves external FET activity IDs and tags without fabricating source IDs for manual activities.
/// Emits visible unsaved draft warnings when exporting uncommitted edits.
/// Pure projection: export failure or cancellation never mutates the workspace.
/// </summary>
public static class TimetableXmlExporter
{
    private static readonly (string ArabicDay, string FrenchPrefix)[] StandardDaysMap =
    [
        (TimetableDays.Monday, "lundi"),
        (TimetableDays.Tuesday, "Mardi"),
        (TimetableDays.Wednesday, "Mercredi"),
        (TimetableDays.Thursday, "Jeudi"),
        (TimetableDays.Friday, "Vendredi"),
        (TimetableDays.Saturday, "Samedi"),
    ];

    private static readonly (string ArabicDay, string FrenchPrefix) SundayMap =
        (TimetableDays.Sunday, "Dimanche");

    private static readonly string[] HourKeys = ["H1", "H2", "H3", "H4"];

    public static string Export(ITimetableWorkspace workspace, TimetableXmlExportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        return Export(workspace.DraftDocument, workspace.IsDirty, options);
    }

    public static string Export(
        TimetableDocument document,
        bool hasUnsavedChanges = false,
        TimetableXmlExportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        options ??= new TimetableXmlExportOptions();

        XDocument xDoc = BuildXmlDocument(document, hasUnsavedChanges, options);
        var settings = new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(false),
            Indent = options.Indent,
            OmitXmlDeclaration = false,
        };

        using var stream = new MemoryStream();
        using (var writer = XmlWriter.Create(stream, settings))
        {
            xDoc.Save(writer);
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    public static byte[] ExportBytes(
        ITimetableWorkspace workspace,
        TimetableXmlExportOptions? options = null)
    {
        string xml = Export(workspace, options);
        return new UTF8Encoding(true).GetBytes(xml);
    }

    public static byte[] ExportBytes(
        TimetableDocument document,
        bool hasUnsavedChanges = false,
        TimetableXmlExportOptions? options = null)
    {
        string xml = Export(document, hasUnsavedChanges, options);
        return new UTF8Encoding(true).GetBytes(xml);
    }

    public static async Task ExportAsync(
        ITimetableWorkspace workspace,
        Stream destinationStream,
        TimetableXmlExportOptions? options = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(destinationStream);
        ct.ThrowIfCancellationRequested();

        byte[] bytes = ExportBytes(workspace, options);
        await destinationStream.WriteAsync(bytes, ct).ConfigureAwait(false);
        await destinationStream.FlushAsync(ct).ConfigureAwait(false);
    }

    public static async Task ExportToFileAsync(
        ITimetableWorkspace workspace,
        string filePath,
        TimetableXmlExportOptions? options = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ct.ThrowIfCancellationRequested();

        byte[] bytes = ExportBytes(workspace, options);
        string? directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        await File.WriteAllBytesAsync(filePath, bytes, ct).ConfigureAwait(false);
    }

    public static XDocument BuildXmlDocument(
        TimetableDocument document,
        bool hasUnsavedChanges,
        TimetableXmlExportOptions options)
    {
        var root = new XElement("Teachers_Timetable");
        if (hasUnsavedChanges)
        {
            root.Add(new XAttribute("hasUnsavedChanges", "true"));
            root.Add(new XAttribute("unsavedDraftWarning", "This timetable export contains unsaved changes"));
        }

        var xDoc = new XDocument(
            new XDeclaration("1.0", "utf-8", "yes"),
            root);

        if (hasUnsavedChanges)
        {
            root.Add(new XComment(" WARNING: This export contains unsaved changes from an active draft session. "));
        }

        // Determine which days to include (include Sunday if document has Sunday activities or if requested)
        bool hasSundayActivities = document.Activities.Any(a =>
            string.Equals(a.Span.Day, TimetableDays.Sunday, StringComparison.Ordinal));
        bool includeSunday = options.IncludeSunday || hasSundayActivities;

        var daysToExport = new List<(string ArabicDay, string FrenchPrefix)>(StandardDaysMap);
        if (includeSunday)
        {
            daysToExport.Add(SundayMap);
        }

        // Collect all distinct teachers in canonical order
        List<string> orderedTeacherKeys = CollectTeacherKeys(document);

        // Group activities by teacher key for fast lookup
        var activitiesByTeacher = document.Activities
            .GroupBy(a => a.TeacherKey, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        foreach (string teacherKey in orderedTeacherKeys)
        {
            TeacherIdentity teacherIdentity = document.ResolveTeacher(teacherKey);
            string teacherXmlName = GetXmlTeacherName(teacherIdentity);

            var teacherElem = new XElement("Teacher", new XAttribute("name", teacherXmlName));

            activitiesByTeacher.TryGetValue(teacherKey, out List<TimetableActivity>? teacherActivities);
            teacherActivities ??= [];

            foreach (var (arabicDay, frenchPrefix) in daysToExport)
            {
                // Export Morning half-day
                teacherElem.Add(BuildHalfDayElement(
                    arabicDay,
                    frenchPrefix,
                    DayPeriod.Morning,
                    teacherActivities,
                    options.DayNamingStyle));

                // Export Afternoon half-day
                teacherElem.Add(BuildHalfDayElement(
                    arabicDay,
                    frenchPrefix,
                    DayPeriod.Afternoon,
                    teacherActivities,
                    options.DayNamingStyle));
            }

            root.Add(teacherElem);
        }

        return xDoc;
    }

    private static XElement BuildHalfDayElement(
        string arabicDay,
        string frenchPrefix,
        DayPeriod period,
        List<TimetableActivity> teacherActivities,
        TimetableXmlDayNamingStyle namingStyle)
    {
        string suffix = period == DayPeriod.Morning ? "_m" : "_s";
        string dayXmlName = namingStyle == TimetableXmlDayNamingStyle.ArabicSuffix
            ? $"{arabicDay}{suffix}"
            : $"{frenchPrefix}{suffix}";

        var dayElem = new XElement("Day", new XAttribute("name", dayXmlName));

        foreach (string hourKey in HourKeys)
        {
            var matchingActivities = teacherActivities.Where(a =>
                string.Equals(a.Span.Day, arabicDay, StringComparison.Ordinal)
                && a.Span.Period == period
                && a.Span.SlotKeys.Contains(hourKey, StringComparer.OrdinalIgnoreCase))
                .ToList();

            var hourElem = new XElement("Hour", new XAttribute("name", hourKey));

            if (matchingActivities.Count > 0)
            {
                foreach (TimetableActivity act in matchingActivities)
                {
                    // 1. Activity identity: preserve external FET ID if present, otherwise output internal_id without masquerading
                    if (act.SourceMetadata.HasSourceActivityId)
                    {
                        hourElem.Add(new XElement("Activity", new XAttribute("id", act.SourceMetadata.SourceActivityId!)));
                    }
                    else
                    {
                        // Internal manual activity ID distinct from external FET id
                        hourElem.Add(new XElement("Activity", new XAttribute("internal_id", act.Id)));
                    }

                    // 2. Subject
                    string subjectName = !string.IsNullOrWhiteSpace(act.Subject.SubjectName)
                        ? act.Subject.SubjectName
                        : act.Subject.SourceName;
                    hourElem.Add(new XElement("Subject", new XAttribute("name", subjectName)));

                    // 3. Activity Tag (if present)
                    if (!string.IsNullOrWhiteSpace(act.SourceMetadata.SourceTag))
                    {
                        hourElem.Add(new XElement("Activity_Tag", new XAttribute("name", act.SourceMetadata.SourceTag)));
                    }

                    // 4. Students
                    if (act.StudentGroups.Count > 0)
                    {
                        foreach (StudentGroupReference group in act.StudentGroups)
                        {
                            foreach (string label in group.OriginalLabel.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                            {
                                hourElem.Add(new XElement("Students", new XAttribute("name", label)));
                            }
                        }
                    }
                    else if (!string.IsNullOrWhiteSpace(act.StudentsLabel))
                    {
                        hourElem.Add(new XElement("Students", new XAttribute("name", act.StudentsLabel)));
                    }

                    // 5. Room (if assigned)
                    if (!act.Room.IsEmpty && !string.IsNullOrWhiteSpace(act.Room.OriginalLabel))
                    {
                        hourElem.Add(new XElement("Room", new XAttribute("name", act.Room.OriginalLabel)));
                    }
                }
            }

            dayElem.Add(hourElem);
        }

        return dayElem;
    }

    private static List<string> CollectTeacherKeys(TimetableDocument document)
    {
        var keys = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Teachers list from document metadata
        foreach (TimetableTeacherMeta meta in document.Teachers)
        {
            if (!string.IsNullOrWhiteSpace(meta.Key) && seen.Add(meta.Key))
            {
                keys.Add(meta.Key);
            }
        }

        // 2. TeacherMetaByKey
        foreach (string key in document.TeacherMetaByKey.Keys)
        {
            if (!string.IsNullOrWhiteSpace(key) && seen.Add(key))
            {
                keys.Add(key);
            }
        }

        // 3. Any additional teachers appearing in Activities
        foreach (TimetableActivity act in document.Activities)
        {
            if (!string.IsNullOrWhiteSpace(act.TeacherKey) && seen.Add(act.TeacherKey))
            {
                keys.Add(act.TeacherKey);
            }
        }

        return keys;
    }

    private static string GetXmlTeacherName(TeacherIdentity identity)
    {
        if (!string.IsNullOrWhiteSpace(identity.SourceName) && !TeacherIdentity.IsStorageKey(identity.SourceName))
        {
            return identity.SourceName;
        }

        return identity.GetSafeDisplayName();
    }
}
