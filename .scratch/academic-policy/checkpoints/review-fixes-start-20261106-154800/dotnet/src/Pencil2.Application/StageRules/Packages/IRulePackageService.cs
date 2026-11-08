namespace Pencil2.Application.StageRules.Packages;

public sealed record RulePackageReview(
    Guid? Token, RulePackagePreview? Preview, IReadOnlyList<RulePackageDiagnostic> Diagnostics,
    bool LegacyPolicyUnavailable, string? CanonicalJson, RulePackageCorrectionRequest? CorrectionRequest = null);

public sealed record RulePackageExport(
    int RuleSetId, int Revision, string? CanonicalJson, bool LegacyPolicyUnavailable,
    IReadOnlyList<RulePackageDiagnostic> Diagnostics);

public sealed record RulePackageRevision(int RuleSetId, int Revision, bool IsActive);

public interface IRulePackageService
{
    Task<IReadOnlyList<RulePackageRevision>> ListRevisionsAsync(string schoolYear, string cycleCode,
        CancellationToken ct = default);

    Task<RulePackageReview> PreviewAsync(string schoolYear, string cycleCode, string json,
        CancellationToken ct = default);

    Task<int> PublishAsync(Guid token, string reason, CancellationToken ct = default);

    Task<int> PublishHistoricalAsync(Guid token, RulePackageCorrectionRequest request, CancellationToken ct = default);

    void Cancel(Guid token);

    Task<RulePackageExport> ExportAsync(string schoolYear, string cycleCode, int? ruleSetId,
        CancellationToken ct = default);
}
