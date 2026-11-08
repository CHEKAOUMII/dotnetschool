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

/// <summary>Deterministic FET teacher matching; suggestions never become automatic matches.</summary>
public static class FetTeacherResolver
{
    private static readonly Regex PlaceholderPattern = new(
        @"^[A-Z]{2,}\d{2}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static FetTeacherResolution Resolve(
        string? teacherRaw,
        IReadOnlyCollection<Teacher> teachers,
        IReadOnlyCollection<TeacherAlias> aliases)
    {
        ArgumentNullException.ThrowIfNull(teachers);
        ArgumentNullException.ThrowIfNull(aliases);

        string raw = teacherRaw?.Trim() ?? string.Empty;
        string nameKey = TeacherNameKey.NormalizeIdentityKey(raw);
        string identityKey = nameKey.Length > 0 ? $"name:{nameKey}" : $"source:{raw}";

        var directory = new TeacherDirectory(teachers, aliases);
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
        TeacherDirectory directory)
    {
        string? cinKey = TeacherCode.TryNormalizeCin(raw);
        if (cinKey is not null)
        {
            FetTeacherResolution? cinMatch = ResolveCin(raw, cinKey, identityKey, directory);
            if (cinMatch is not null)
            {
                return cinMatch;
            }

            identityKey = $"cin:{cinKey}";
        }

        FetTeacherResolution? aliasMatch = ResolveAlias(raw, nameKey, identityKey, directory);
        if (aliasMatch is not null)
        {
            return aliasMatch;
        }

        return ResolveName(raw, nameKey, identityKey, directory)
            ?? Unmatched(raw, "unmatched", "none", identityKey);
    }

    private static FetTeacherResolution? ResolveCin(
        string raw,
        string cinKey,
        string identityKey,
        TeacherDirectory directory)
    {
        List<Teacher> candidates = directory.Teachers
            .Where(teacher => TeacherCode.TryNormalizeCin(teacher.Cin) == cinKey)
            .GroupBy(teacher => teacher.Id)
            .Select(group => group.First())
            .OrderBy(teacher => teacher.Id)
            .ToList();
        return ResolveCandidates(raw, "cin", identityKey, candidates);
    }

    private static FetTeacherResolution? ResolveAlias(
        string raw,
        string nameKey,
        string identityKey,
        TeacherDirectory directory)
    {
        if (nameKey.Length == 0)
        {
            return null;
        }

        List<Teacher> candidates = directory.Aliases
            .Where(alias => directory.TeacherById.ContainsKey(alias.TeacherId)
                && TeacherNameKey.NormalizeIdentityKey(alias.AliasName) == nameKey)
            .Select(alias => directory.TeacherById[alias.TeacherId])
            .DistinctBy(teacher => teacher.Id)
            .OrderBy(teacher => teacher.Id)
            .ToList();
        return ResolveCandidates(raw, "alias", identityKey, candidates);
    }

    private static FetTeacherResolution? ResolveName(
        string raw,
        string nameKey,
        string identityKey,
        TeacherDirectory directory)
    {
        if (nameKey.Length == 0)
        {
            return null;
        }

        List<Teacher> candidates = directory.Teachers
            .Where(teacher => TeacherNameKey.NormalizeIdentityKey(teacher.FullName) == nameKey
                || TeacherNameKey.NormalizeIdentityKey(teacher.FullNameFr) == nameKey)
            .GroupBy(teacher => teacher.Id)
            .Select(group => group.First())
            .OrderBy(teacher => teacher.Id)
            .ToList();
        return ResolveCandidates(raw, "name", identityKey, candidates);
    }

    private static FetTeacherResolution? ResolveCandidates(
        string raw,
        string method,
        string identityKey,
        List<Teacher> candidates)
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

    private sealed class TeacherDirectory(
        IReadOnlyCollection<Teacher> teachers,
        IReadOnlyCollection<TeacherAlias> aliases)
    {
        public IReadOnlyCollection<Teacher> Teachers { get; } = teachers;
        public IReadOnlyCollection<TeacherAlias> Aliases { get; } = aliases;
        public Dictionary<int, Teacher> TeacherById { get; } =
            teachers.ToDictionary(teacher => teacher.Id);
    }
}
