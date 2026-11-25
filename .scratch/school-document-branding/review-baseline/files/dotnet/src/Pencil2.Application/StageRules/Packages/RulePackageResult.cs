// Pencil2 — parse/validation outcome for rule packages (ticket 10).
namespace Pencil2.Application.StageRules.Packages;

/// <summary>
/// Outcome of parsing one package. On success <see cref="Package"/> is the normalized,
/// validated model and <see cref="ContentHash"/> is the SHA-256 of its canonical bytes;
/// on failure <see cref="Package"/>/<see cref="ContentHash"/> are null and
/// <see cref="Diagnostics"/> lists every detected problem. A package is never partially accepted.
/// </summary>
public sealed record RulePackageResult(
    bool Ok,
    RulePackage? Package,
    string? ContentHash,
    IReadOnlyList<RulePackageDiagnostic> Diagnostics)
{
    /// <summary>Canonical reviewed content, captured independently of the returned model.</summary>
    public string? CanonicalJson { get; private init; }

    internal static RulePackageResult Success(RulePackage package, string canonicalJson, string contentHash) =>
        new(true, package, contentHash, Array.Empty<RulePackageDiagnostic>()) { CanonicalJson = canonicalJson };

    internal static RulePackageResult Failure(IReadOnlyList<RulePackageDiagnostic> diagnostics) =>
        new(false, null, null, diagnostics);
}
