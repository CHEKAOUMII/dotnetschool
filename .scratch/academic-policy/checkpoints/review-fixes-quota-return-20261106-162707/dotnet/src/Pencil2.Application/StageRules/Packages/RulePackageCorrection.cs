using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Pencil2.Application.Auth;

namespace Pencil2.Application.StageRules.Packages;

public sealed record RulePackageCorrectionRequest(
    string SchoolYear,
    string CycleCode,
    int ExpectedRuleSetId,
    int ExpectedRevision,
    string ExpectedStatus,
    string ContentHash,
    string CatalogHash,
    string CanonicalJson,
    string Reason);

public static class RulePackageCorrection
{
    public const string Operation = "rule_package.publish";

    public static CorrectionOperation For(RulePackageCorrectionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        RulePackageCorrectionRequest captured = request with { Reason = string.Empty };
        byte[] content = JsonSerializer.SerializeToUtf8Bytes(captured);
        return new CorrectionOperation(
            Operation,
            request.SchoolYear,
            request.CycleCode,
            Capability.RuleEdit,
            new CorrectionTarget(
                "RuleSet",
                request.ExpectedRuleSetId.ToString(CultureInfo.InvariantCulture),
                InputDigest: Convert.ToHexString(SHA256.HashData(content))));
    }
}
