// Step 2b: in-memory lookup snapshot backing the resolve chain. Alias and label
// indexes keep EVERY candidate: ambiguity is counted at resolve time (§4 —
// ambiguous aliases quarantine, never first-match-wins). Cycle scope isolates
// stages: level/section/stream indexes are cycle-scoped with no cross-cycle
// fallback; subject codes are global (natural PK); teacher aliases are year-scoped.
using Pencil2.Application.Aliases;
using Pencil2.Domain.Lookups;

namespace Pencil2.Infrastructure.Importer.LookupResolve;

public sealed class LookupCatalog
{
    private readonly Dictionary<string, Dictionary<string, string>> _globalCodes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, Dictionary<string, string>>> _scopedCodes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, Dictionary<string, List<string>>>> _aliases = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, Dictionary<string, List<string>>>> _labels = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<NameCandidate>> _candidates = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> _candidateCodes = new(StringComparer.Ordinal);
    private readonly HashSet<string> _knownCycles = new(StringComparer.OrdinalIgnoreCase);

    public void AddGlobalCode(string kind, string code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return;
        }

        string trimmed = code.Trim();
        Dictionary<string, string> byUpper = _globalCodes.GetOrAdd(kind);
        byUpper.TryAdd(trimmed.ToUpperInvariant(), trimmed);
        AddCandidate(kind, trimmed, trimmed);
    }

    public void AddScopedCode(string kind, string scope, string code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return;
        }

        string trimmed = code.Trim();
        Dictionary<string, Dictionary<string, string>> byScope = _scopedCodes.GetOrAdd(kind);
        Dictionary<string, string> byUpper = byScope.GetOrAdd(scope ?? string.Empty);
        byUpper.TryAdd(trimmed.ToUpperInvariant(), trimmed);
        AddCandidate(kind, trimmed, trimmed);
    }

    public void AddLabel(string kind, string scope, string? label, string code)
    {
        if (string.IsNullOrWhiteSpace(label) || string.IsNullOrWhiteSpace(code))
        {
            return;
        }

        string normalized = LookupNormalizer.Normalize(label);
        if (normalized.Length == 0)
        {
            return;
        }

        AddToIndex(_labels, kind, scope ?? string.Empty, normalized, code.Trim());
        AddCandidate(kind, label.Trim(), code.Trim());
    }

    public void AddAlias(string kind, string scope, string? normalizedAlias, string canonical)
    {
        if (string.IsNullOrWhiteSpace(normalizedAlias) || string.IsNullOrWhiteSpace(canonical))
        {
            return;
        }

        AddToIndex(_aliases, kind, scope ?? string.Empty, normalizedAlias, canonical.Trim());
    }

    public void RegisterCycle(string code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return;
        }

        _knownCycles.Add(code.Trim());
        AddGlobalCode(LookupKinds.Cycle, code.Trim());
    }

    public bool IsKnownCycle(string? code) => code is not null && _knownCycles.Contains(code);

    public IReadOnlySet<string> KnownCycles => _knownCycles;

    public bool TryExactGlobal(string kind, string raw, out string canonical)
    {
        canonical = string.Empty;
        return _globalCodes.TryGetValue(kind, out Dictionary<string, string>? byUpper)
            && byUpper.TryGetValue(raw.ToUpperInvariant(), out canonical!);
    }

    public bool TryExactScoped(string kind, string scope, string raw, out string canonical)
    {
        canonical = string.Empty;
        return _scopedCodes.TryGetValue(kind, out Dictionary<string, Dictionary<string, string>>? byScope)
            && byScope.TryGetValue(scope ?? string.Empty, out Dictionary<string, string>? byUpper)
            && byUpper.TryGetValue(raw.ToUpperInvariant(), out canonical!);
    }

    /// <summary>Alias hit list for ONE scope (no fallback — stage isolation).</summary>
    public IReadOnlyList<string> AliasCandidates(string kind, string scope, string normalized) =>
        FindInIndex(_aliases, kind, scope ?? string.Empty, normalized);

    /// <summary>Label hit list for ONE scope (no fallback — stage isolation).</summary>
    public IReadOnlyList<string> LabelCandidates(string kind, string scope, string normalized) =>
        FindInIndex(_labels, kind, scope ?? string.Empty, normalized);

    public IReadOnlyList<NameCandidate> Candidates(string kind) =>
        _candidates.TryGetValue(kind, out List<NameCandidate>? list) ? list : [];

    public string CandidateCode(string kind, int index) =>
        _candidateCodes.TryGetValue(kind, out List<string>? codes)
        && index >= 0 && index < codes.Count ? codes[index] : string.Empty;

    public IReadOnlySet<string> ScopedCodes(string kind, string scope) =>
        _scopedCodes.TryGetValue(kind, out Dictionary<string, Dictionary<string, string>>? byScope)
        && byScope.TryGetValue(scope ?? string.Empty, out Dictionary<string, string>? byUpper)
            ? new HashSet<string>(byUpper.Values, StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    private void AddCandidate(string kind, string displayName, string code)
    {
        if (displayName.Length == 0 || code.Length == 0)
        {
            return;
        }

        List<NameCandidate> list = _candidates.GetOrAdd(kind);
        List<string> codes = _candidateCodes.GetOrAdd(kind);
        for (int i = 0; i < list.Count; i++)
        {
            if (string.Equals(list[i].Name, displayName, StringComparison.Ordinal)
                && string.Equals(codes[i], code, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }

        list.Add(new NameCandidate(list.Count, displayName));
        codes.Add(code);
    }

    private static void AddToIndex(
        Dictionary<string, Dictionary<string, Dictionary<string, List<string>>>> index,
        string kind, string scope, string normalized, string canonical)
    {
        Dictionary<string, Dictionary<string, List<string>>> byScope = index.GetOrAdd(kind);
        Dictionary<string, List<string>> byNorm = byScope.GetOrAdd(scope);
        List<string> codes = byNorm.GetOrAdd(normalized);
        if (!codes.Contains(canonical, StringComparer.OrdinalIgnoreCase))
        {
            codes.Add(canonical);
        }
    }

    private static List<string> FindInIndex(
        Dictionary<string, Dictionary<string, Dictionary<string, List<string>>>> index,
        string kind, string scope, string normalized) =>
        index.TryGetValue(kind, out Dictionary<string, Dictionary<string, List<string>>>? byScope)
        && byScope.TryGetValue(scope, out Dictionary<string, List<string>>? byNorm)
        && byNorm.TryGetValue(normalized, out List<string>? codes)
            ? codes
            : [];
}

internal static class LookupCatalogDictionaryExtensions
{
    public static TValue GetOrAdd<TKey, TValue>(
        this Dictionary<TKey, TValue> map, TKey key)
        where TKey : notnull
        where TValue : new()
    {
        if (!map.TryGetValue(key, out TValue? value))
        {
            value = new TValue();
            map[key] = value;
        }

        return value;
    }
}
