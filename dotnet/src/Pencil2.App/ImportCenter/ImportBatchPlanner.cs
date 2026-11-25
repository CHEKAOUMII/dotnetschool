// Batch helpers for the Grades card (design §8, R5): file collection, duplicate
// detection and the (year, cycle) grouping key. Kept free of view state so the
// rules can be tested without a WPF dispatcher.
using System.Globalization;
using System.Text.RegularExpressions;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.NotesCc;

namespace Pencil2.App.ImportCenter;

/// <summary>The destination a NotesCC file describes, used to group a batch.</summary>
public sealed record BatchDestination(
    string GroupKey,
    string SchoolYear,
    string CycleCode,
    string CycleLabelAr,
    bool IsKnownCycle);

public static class ImportBatchPlanner
{
    private const string KeySeparator = "\u001F";

    private static readonly Regex NameTimestamp = new(
        @"[_-](\d{14})\.xlsx$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// R5.1: the Grades card accepts .xlsx only and ignores Excel lock files. Paths
    /// are de-duplicated case-insensitively so dropping a folder twice is harmless.
    /// </summary>
    public static IReadOnlyList<string> FilterPaths(IEnumerable<string>? paths)
    {
        if (paths is null)
        {
            return Array.Empty<string>();
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (string candidate in paths)
        {
            if (string.IsNullOrWhiteSpace(candidate))
            {
                continue;
            }

            string path;
            try
            {
                path = Path.GetFullPath(candidate);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                continue;
            }

            string fileName = Path.GetFileName(path);
            if (fileName.StartsWith("~$", StringComparison.Ordinal))
            {
                continue;
            }

            if (!string.Equals(Path.GetExtension(path), ".xlsx", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (seen.Add(path))
            {
                result.Add(path);
            }
        }

        return result;
    }

    /// <summary>Collects the top folder by default, or every subfolder on request (R5.1).</summary>
    public static IReadOnlyList<string> CollectFolder(string folder, bool includeSubfolders)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            return Array.Empty<string>();
        }

        var enumerationOptions = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = includeSubfolders,
        };
        try
        {
            return FilterPaths(Directory.EnumerateFiles(folder, "*.xlsx", enumerationOptions));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Serilog.Log.Warning(ex, "Failed to enumerate import batch folder {Folder}", folder);
            return Array.Empty<string>();
        }
    }

    /// <summary>
    /// R5.3: the export timestamp is the 14-digit `ddMMyyyyHHmmss` suffix; files
    /// without one fall back to the modification time.
    /// </summary>
    public static DateTime ResolveTimestamp(string path)
    {
        string fileName = Path.GetFileName(path);
        Match match = NameTimestamp.Match(fileName);
        if (match.Success
            && DateTime.TryParseExact(
                match.Groups[1].ValueSpan,
                "ddMMyyyyHHmmss",
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeLocal,
                out DateTime fromName))
        {
            return fromName;
        }

        try
        {
            return File.Exists(path) ? File.GetLastWriteTime(path) : DateTime.MinValue;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return DateTime.MinValue;
        }
    }

    /// <summary>
    /// D13 is the year (design §3.4); an unreadable label still keeps its files in
    /// their own group so the preview can report the block.
    /// </summary>
    public static BatchDestination ResolveDestination(NotesCcIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(identity);

        NotesCcYearResolution year = NotesCcYear.Resolve(identity.YearLabel, identity.YearId);
        string schoolYear = year.SchoolYear ?? identity.YearLabel.Trim();
        string yearKey = year.SchoolYear ?? ImportNormalizer.NormalizeKey(identity.YearLabel);

        NotesCcCycleResolution cycle = NotesCcCycle.Resolve(identity.LevelCode, identity.LevelLabel);
        string cycleCode = cycle.CycleCode ?? string.Empty;
        string cycleKey = cycleCode.Length > 0 ? cycleCode : "unknown:" + cycle.Prefix;
        string groupKey = string.Join(KeySeparator, yearKey, cycleKey);

        return new BatchDestination(
            groupKey,
            schoolYear,
            cycleCode,
            identity.LevelLabel.Trim(),
            cycleCode.Length > 0);
    }

    /// <summary>Sets the item's grouping fields and a readable destination summary.</summary>
    public static void AssignDestination(BatchFileItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.Identity is null)
        {
            return;
        }

        BatchDestination destination = ResolveDestination(item.Identity);
        item.SetGroup(
            destination.GroupKey,
            destination.SchoolYear,
            destination.CycleCode,
            destination.CycleLabelAr,
            BuildDestination(item.Identity, destination));
    }

    /// <summary>Class · subject · session · year · cycle (R8.1).</summary>
    public static string BuildDestination(NotesCcIdentity identity, BatchDestination destination)
    {
        NotesCcSubjectResolution subject =
            NotesCcSubjectResolver.Resolve(identity.SubjectCode, identity.SubjectLabel);

        string[] parts =
        [
            identity.Section.Trim(),
            subject.Label ?? identity.SubjectLabel.Trim(),
            identity.Session.Trim(),
            destination.SchoolYear,
            destination.CycleLabelAr,
        ];

        return string.Join(" · ", parts.Where(part => part.Length > 0));
    }

    /// <summary>
    /// R5.3 key: school, year, class, subject and semester. The subject uses the
    /// resolved catalog code when possible so `#0019#` and `0019` collide.
    /// </summary>
    public static string DuplicateKey(NotesCcIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(identity);

        NotesCcYearResolution year = NotesCcYear.Resolve(identity.YearLabel, identity.YearId);
        NotesCcSubjectResolution subject =
            NotesCcSubjectResolver.Resolve(identity.SubjectCode, identity.SubjectLabel);

        string subjectKey = subject.Code ?? string.Empty;
        if (subjectKey.Length == 0)
        {
            subjectKey = Normalize(identity.SubjectCode);
        }

        if (subjectKey.Length == 0)
        {
            subjectKey = Normalize(identity.SubjectLabel);
        }

        string semester = NotesCcSemester.Resolve(identity.Session)
            ?? ImportNormalizer.NormalizeKey(identity.Session);

        return string.Join(
            KeySeparator,
            Normalize(identity.SchoolCode),
            year.SchoolYear ?? ImportNormalizer.NormalizeKey(identity.YearLabel),
            Normalize(identity.Section),
            subjectKey,
            semester);
    }

    /// <summary>
    /// Marks every file but the newest of its duplicate key as
    /// <see cref="BatchFileStatus.Duplicate"/>. The timestamp is the file-name
    /// export time, else the modification time; the path is a stable tie-breaker.
    /// </summary>
    public static void MarkDuplicates(
        IReadOnlyList<BatchFileItem> items,
        Func<BatchFileItem, BatchFileItem, string?>? describe = null)
    {
        ArgumentNullException.ThrowIfNull(items);

        IEnumerable<IGrouping<string, BatchFileItem>> groups = items
            .Where(item => item.Identity is not null)
            .GroupBy(item => DuplicateKey(item.Identity!), StringComparer.Ordinal);

        foreach (IGrouping<string, BatchFileItem> group in groups)
        {
            List<BatchFileItem> ordered = group
                .OrderByDescending(item => item.Timestamp)
                .ThenBy(item => item.Path, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (ordered.Count < 2)
            {
                continue;
            }

            BatchFileItem newest = ordered[0];
            foreach (BatchFileItem duplicate in ordered.Skip(1))
            {
                duplicate.MarkDuplicate(newest, describe?.Invoke(duplicate, newest));
            }
        }
    }

    /// <summary>Builds the (year, cycle) groups in a deterministic order.</summary>
    public static IReadOnlyList<BatchGroupItem> BuildGroups(
        IEnumerable<BatchFileItem> items,
        Pencil2.App.Services.ILocalizer localizer)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(localizer);

        return items
            .Where(item => item.Identity is not null && item.GroupKey.Length > 0)
            .GroupBy(item => item.GroupKey, StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                BatchFileItem first = group.First();
                return new BatchGroupItem(
                    group.Key,
                    first.GroupYear,
                    first.GroupCycleCode,
                    first.GroupCycleLabel,
                    group.ToList(),
                    localizer);
            })
            .OrderByDescending(group => group.ImportableCount)
            .ThenBy(group => group.SchoolYear, StringComparer.OrdinalIgnoreCase)
            .ThenBy(group => group.CycleCode, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static bool SameSchoolYear(string? left, string? right)
    {
        string a = ImportNormalizer.NormalizeSchoolYear(left) ?? ImportNormalizer.NormalizeKey(left);
        string b = ImportNormalizer.NormalizeSchoolYear(right) ?? ImportNormalizer.NormalizeKey(right);
        return a.Length > 0 && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    private static string Normalize(string? value) =>
        ImportNormalizer.NormalizeKey(value).Replace("#", string.Empty, StringComparison.Ordinal);
}
