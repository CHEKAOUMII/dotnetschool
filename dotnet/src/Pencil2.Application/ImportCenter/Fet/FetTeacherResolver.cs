using System.Text.RegularExpressions;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;

namespace Pencil2.Application.ImportCenter.Fet;

public sealed record FetTeacherResolution(
    string SourceName,
    int? TeacherId,
    string? TeacherName,
    string MatchStatus,
    string Method,
    IReadOnlyList<int> CandidateTeacherIds,
    string IdentityKey)
{
    public bool IsMatched => TeacherId is > 0
        && MatchStatus is "cin" or "matched" or "manual";
}

/// <summary>
/// Indexes one freshly loaded teacher directory (CIN, saved alias, and name
/// lookups) so resolving many FET source names in one validation or commit
/// operation does not rebuild the directory per name. A directory is scoped
/// to the operation that loaded its teachers; it is never cached across
/// operations, so preview and commit still resolve against fresh data.
/// </summary>
internal sealed class FetTeacherDirectory
{
    private readonly Dictionary<string, IReadOnlyList<Teacher>> _byCin;
    private readonly Dictionary<string, IReadOnlyList<Teacher>> _byAliasName;
    private readonly Dictionary<string, IReadOnlyList<Teacher>> _byName;

    internal FetTeacherDirectory(
        IReadOnlyCollection<Teacher> teachers,
        IReadOnlyCollection<TeacherAlias> aliases)
    {
        ArgumentNullException.ThrowIfNull(teachers);
        ArgumentNullException.ThrowIfNull(aliases);

        Dictionary<int, Teacher> teacherById = teachers.ToDictionary(teacher => teacher.Id);

        var byCin = NewBuckets();
        foreach (Teacher teacher in teachers)
        {
            string? cinKey = TeacherCode.TryNormalizeCin(teacher.Cin);
            if (cinKey is not null)
            {
                AddDistinct(byCin, cinKey, teacher);
            }
        }

        var byName = NewBuckets();
        foreach (Teacher teacher in teachers)
        {
            AddDistinct(byName, TeacherNameKey.NormalizeIdentityKey(teacher.FullName), teacher);
            AddDistinct(byName, TeacherNameKey.NormalizeIdentityKey(teacher.FullNameFr), teacher);
        }

        var byAliasName = NewBuckets();
        foreach (TeacherAlias alias in aliases)
        {
            if (teacherById.TryGetValue(alias.TeacherId, out Teacher? teacher))
            {
                AddDistinct(
                    byAliasName,
                    TeacherNameKey.NormalizeIdentityKey(alias.AliasName),
                    teacher);
            }
        }

        _byCin = Freeze(byCin);
        _byAliasName = Freeze(byAliasName);
        _byName = Freeze(byName);
    }

    public FetTeacherResolution Resolve(string? teacherRaw) =>
        FetTeacherResolver.Resolve(teacherRaw, this);

    internal IReadOnlyList<Teacher> CandidatesByCin(string cinKey) =>
        _byCin.GetValueOrDefault(cinKey) ?? [];

    internal IReadOnlyList<Teacher> CandidatesByAliasName(string nameKey) =>
        _byAliasName.GetValueOrDefault(nameKey) ?? [];

    internal IReadOnlyList<Teacher> CandidatesByName(string nameKey) =>
        _byName.GetValueOrDefault(nameKey) ?? [];

    private static Dictionary<string, Dictionary<int, Teacher>> NewBuckets() => new(StringComparer.Ordinal);

    private static void AddDistinct(
        Dictionary<string, Dictionary<int, Teacher>> buckets,
        string key,
        Teacher teacher)
    {
        if (!buckets.TryGetValue(key, out Dictionary<int, Teacher>? bucket))
        {
            bucket = [];
            buckets[key] = bucket;
        }

        bucket.TryAdd(teacher.Id, teacher);
    }

    private static Dictionary<string, IReadOnlyList<Teacher>> Freeze(
        Dictionary<string, Dictionary<int, Teacher>> buckets)
    {
        var frozen = new Dictionary<string, IReadOnlyList<Teacher>>(StringComparer.Ordinal);
        foreach ((string key, Dictionary<int, Teacher> bucket) in buckets)
        {
            frozen[key] = bucket.Values.OrderBy(teacher => teacher.Id).ToList();
        }

        return frozen;
    }
}

/// <summary>Deterministic FET teacher matching; suggestions never become automatic matches.</summary>
public static class FetTeacherResolver
{
    private static readonly Regex PlaceholderPattern = new(
        @"^[A-Z]{2,}\d{2}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    internal static FetTeacherDirectory CreateDirectory(
        IReadOnlyCollection<Teacher> teachers,
        IReadOnlyCollection<TeacherAlias> aliases) => new(teachers, aliases);

    public static FetTeacherResolution Resolve(
        string? teacherRaw,
        IReadOnlyCollection<Teacher> teachers,
        IReadOnlyCollection<TeacherAlias> aliases)
    {
        ArgumentNullException.ThrowIfNull(teachers);
        ArgumentNullException.ThrowIfNull(aliases);

        return Resolve(teacherRaw, new FetTeacherDirectory(teachers, aliases));
    }

    internal static FetTeacherResolution Resolve(string? teacherRaw, FetTeacherDirectory directory)
    {
        ArgumentNullException.ThrowIfNull(directory);

        string raw = teacherRaw?.Trim() ?? string.Empty;
        string nameKey = TeacherNameKey.NormalizeIdentityKey(raw);
        string identityKey = nameKey.Length > 0 ? $"name:{nameKey}" : $"source:{raw}";

        FetTeacherResolution resolution =
            ResolveFromDirectory(raw, nameKey, identityKey, directory);

        // F3: the placeholder pattern is the last resort. A CIN, a saved alias or
        // an exact name that merely looks like a placeholder is a real mapping
        // (e.g. a teacher the user matched by hand in an earlier import).
        return resolution.MatchStatus == "unmatched"
            && PlaceholderPattern.IsMatch(raw.ToUpperInvariant())
                ? Unmatched(raw, "placeholder", "placeholder", resolution.IdentityKey)
                : resolution;
    }

    private static FetTeacherResolution ResolveFromDirectory(
        string raw,
        string nameKey,
        string identityKey,
        FetTeacherDirectory directory)
    {
        string? cinKey = TeacherCode.TryNormalizeCin(raw);
        if (cinKey is not null)
        {
            FetTeacherResolution? cinMatch = ResolveCandidates(
                raw, "cin", identityKey, directory.CandidatesByCin(cinKey));
            if (cinMatch is not null)
            {
                return cinMatch;
            }

            identityKey = $"cin:{cinKey}";
        }

        FetTeacherResolution? aliasMatch = ResolveCandidates(
            raw, "alias", identityKey, directory.CandidatesByAliasName(nameKey));
        if (aliasMatch is not null)
        {
            return aliasMatch;
        }

        return ResolveCandidates(raw, "name", identityKey, directory.CandidatesByName(nameKey))
            ?? Unmatched(raw, "unmatched", "none", identityKey);
    }

    private static FetTeacherResolution? ResolveCandidates(
        string raw,
        string method,
        string identityKey,
        IReadOnlyList<Teacher> candidates)
    {
        if (candidates.Count == 0)
        {
            return null;
        }

        if (candidates.Count == 1)
        {
            return Matched(raw, candidates[0], method);
        }

        return Ambiguous(raw, method, candidates, identityKey);
    }

    private static FetTeacherResolution Matched(string raw, Teacher teacher, string method) =>
        new(
            raw,
            teacher.Id,
            teacher.FullName,
            method == "cin" ? "cin" : "matched",
            method,
            [teacher.Id],
            $"teacher:{teacher.Id}");

    private static FetTeacherResolution Ambiguous(
        string raw,
        string method,
        IReadOnlyList<Teacher> candidates,
        string identityKey)
    {
        int[] candidateIds = candidates.Select(teacher => teacher.Id).Distinct().Order().ToArray();
        return new FetTeacherResolution(raw, null, null, "ambiguous", method, candidateIds, identityKey);
    }

    private static FetTeacherResolution Unmatched(
        string raw,
        string status,
        string method,
        string identityKey) =>
        new(raw, null, null, status, method, [], identityKey);
}
