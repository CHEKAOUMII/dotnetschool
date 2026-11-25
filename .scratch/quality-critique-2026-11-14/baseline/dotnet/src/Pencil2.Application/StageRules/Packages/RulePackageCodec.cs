// Pencil2 — public codec facade for the offline rule-package format (ticket 10).
// Parse is the only entry point that trusts the input text; export is serialization of
// the same supported schema. Neither touches a database.
namespace Pencil2.Application.StageRules.Packages;

/// <summary>
/// Offline rule-package codec. <see cref="Parse(string?, RulePackageValidationContext)"/>
/// validates strictly (structure, catalog/destination scope, duplicates, numeric ranges,
/// weights, band coverage) and returns either a normalized package plus its content hash,
/// or structured diagnostics — never a partially accepted package.
/// <see cref="Serialize(RulePackage, bool)"/> is the export path (roundtrip of the same schema).
/// The hash binds confirmation to the reviewed content, not to any file path or timestamp.
/// </summary>
public static class RulePackageCodec
{
    /// <summary>Parses, validates and normalizes one package against the destination/catalog context.</summary>
    public static RulePackageResult Parse(string? json, RulePackageValidationContext context) =>
        RulePackageReader.Read(json, context);

    /// <summary>Serializes a model; only a successfully parsed model is guaranteed normalized and validated.</summary>
    public static string Serialize(RulePackage package, bool indented = false) =>
        RulePackageWriter.Serialize(package, indented);

    /// <summary>SHA-256 (lowercase hex) of the canonical compact bytes of a normalized package.</summary>
    public static string ContentHash(RulePackage package) =>
        RulePackageWriter.ContentHash(package);
}
