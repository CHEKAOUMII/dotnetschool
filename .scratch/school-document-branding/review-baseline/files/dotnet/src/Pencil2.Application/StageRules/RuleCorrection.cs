using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Pencil2.Application.Auth;

namespace Pencil2.Application.StageRules;

public enum RuleCorrectionKind
{
    Coefficient,
    ExamCount,
    Weight,
}

public enum RuleCorrectionAction
{
    Edit,
    Reset,
}

public sealed record RuleCorrectionChange(
    RuleCorrectionKind Kind, bool Reset, string SchoolYear, string CycleCode,
    string LevelCode, string StreamCode, string SubjectCode,
    int Value, int ActivityValue, string Reason, string? MemoRef);

public sealed record RuleCorrectionRequest(
    RuleCorrectionChange Change, int ExpectedRuleSetId, int ExpectedRevision);

public interface IRuleCorrectionService
{
    Task<RuleEditResult> CorrectAsync(RuleCorrectionRequest request, CancellationToken ct = default);
}

public static class RuleCorrection
{
    public const string Operation = "rules.publish";

    public static CorrectionOperation For(RuleCorrectionRequest request)
    {
        var captured = request with { Change = request.Change with { Reason = string.Empty } };
        byte[] content = JsonSerializer.SerializeToUtf8Bytes(captured);
        return new CorrectionOperation(Operation, request.Change.SchoolYear, request.Change.CycleCode,
            Capability.RuleEdit, new CorrectionTarget("RuleSet",
                request.ExpectedRuleSetId.ToString(CultureInfo.InvariantCulture),
                InputDigest: Convert.ToHexString(SHA256.HashData(content))));
    }
}
