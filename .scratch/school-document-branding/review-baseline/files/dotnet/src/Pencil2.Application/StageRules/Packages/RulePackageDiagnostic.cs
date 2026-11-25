// Pencil2 — offline academic-rules package diagnostics (ticket 10).
using System.Text.Json;

namespace Pencil2.Application.StageRules.Packages;

/// <summary>Structured diagnostic for a rejected package. Paths are '$'-rooted JSON paths (e.g. '$.coefficients[3].coefficient').</summary>
public sealed record RulePackageDiagnostic(string Code, string Path, string Message);

/// <summary>Stable diagnostic codes; safe to branch on in UI and tests.</summary>
public static class RulePackageDiagnosticCodes
{
    public const string InputTooLarge = "PACKAGE_INPUT_TOO_LARGE";
    public const string MalformedJson = "PACKAGE_MALFORMED_JSON";
    public const string UnexpectedRoot = "PACKAGE_UNEXPECTED_ROOT";
    public const string UnsupportedSchema = "PACKAGE_UNSUPPORTED_SCHEMA";
    public const string UnsupportedAlgorithm = "PACKAGE_UNSUPPORTED_ALGORITHM";
    public const string UnknownField = "PACKAGE_UNKNOWN_FIELD";
    public const string DuplicateJsonProperty = "PACKAGE_DUPLICATE_JSON_PROPERTY";
    public const string MissingRequired = "PACKAGE_MISSING_REQUIRED";
    public const string TypeMismatch = "PACKAGE_TYPE_MISMATCH";
    public const string NonFiniteNumber = "PACKAGE_NONFINITE_NUMBER";
    public const string OutOfRange = "PACKAGE_OUT_OF_RANGE";
    public const string InvalidSchoolYear = "PACKAGE_INVALID_SCHOOL_YEAR";
    public const string InvalidCycle = "PACKAGE_INVALID_CYCLE";
    public const string ScopeMismatch = "PACKAGE_SCOPE_MISMATCH";
    public const string InvalidCatalogCode = "PACKAGE_INVALID_CATALOG_CODE";
    public const string InvalidLevelStream = "PACKAGE_INVALID_LEVEL_STREAM";
    public const string DuplicateRuleKey = "PACKAGE_DUPLICATE_RULE_KEY";
    public const string InvalidSourceKind = "PACKAGE_INVALID_SOURCE_KIND";
    public const string InvalidProvenance = "PACKAGE_INVALID_PROVENANCE";
    public const string InvalidApplicability = "PACKAGE_INVALID_APPLICABILITY";
    public const string InvalidPassScale = "PACKAGE_INVALID_PASS_SCALE";
    public const string InvalidBand = "PACKAGE_INVALID_BAND";
    public const string BandsGap = "PACKAGE_BANDS_GAP";
    public const string BandsOverlap = "PACKAGE_BANDS_OVERLAP";
    public const string TooManyRows = "PACKAGE_TOO_MANY_ROWS";
    public const string TooManyErrors = "PACKAGE_TOO_MANY_ERRORS";
    public const string WeightSumMismatch = "PACKAGE_WEIGHT_SUM_MISMATCH";
    public const string InvalidRiskParameters = "PACKAGE_INVALID_RISK_PARAMETERS";
}

/// <summary>JSON reader options shared by every rule-package parse; strict, no leniency.</summary>
internal static class RulePackageJson
{
    public static readonly JsonDocumentOptions StrictOptions = new()
    {
        MaxDepth = RulePackageFormat.MaxDepth,
        CommentHandling = JsonCommentHandling.Disallow,
        AllowTrailingCommas = false,
    };
}
