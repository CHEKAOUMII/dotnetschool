using Pencil2.Application.Auth;

namespace Pencil2.Application.ImportCenter.Fet;

public sealed record FetTeacherMappingPlanItem(
    int TeacherId,
    string AliasName,
    int? OldTeacherId = null,
    int? ExistingAliasId = null,
    string? ExistingAliasName = null,
    string? ExistingAliasNormalized = null,
    string? ExistingAliasSource = null,
    int? ExistingAliasNormalizerVersion = null,
    bool ExistingAliasDeleted = false);

public sealed record FetSectionMappingPlanItem(
    string SourceName,
    string SectionCode,
    string? OldSectionCode = null,
    int? ExistingMappingId = null,
    string? ExistingSectionCode = null,
    string? ExistingSchoolYear = null,
    string? ExistingCycleCode = null);

/// <summary>
/// Persistence port allowing the application mapping services to bind a verified
/// exact effect plan to the active unit of work before applying historical effects.
/// </summary>
public interface IFetMappingCorrectionPlanScope
{
    IDisposable EnterTeacherPlan(
        CorrectionOperation operation,
        string reason,
        string schoolYear,
        string cycleCode,
        long actorUserId,
        int timetableId,
        int nextRevision,
        string generationId,
        string? policyJson,
        string expectedOriginalDataJson,
        string expectedDataJson,
        IReadOnlyList<FetTeacherMappingPlanItem> expectedAliases,
        string beforeJson,
        string afterJson);

    IDisposable EnterSectionPlan(
        CorrectionOperation operation,
        string reason,
        string schoolYear,
        string cycleCode,
        long actorUserId,
        int timetableId,
        int nextRevision,
        string generationId,
        string? policyJson,
        string expectedOriginalDataJson,
        string expectedDataJson,
        IReadOnlyList<FetSectionMappingPlanItem> expectedMappings,
        string beforeJson,
        string afterJson);

    void RequireCompleted();
}

/// <summary>
/// No-op plan scope for unit tests that run outside EF / database transaction.
/// </summary>
public sealed class NullFetMappingCorrectionPlanScope : IFetMappingCorrectionPlanScope
{
    public static readonly NullFetMappingCorrectionPlanScope Instance = new();

    private sealed class NoopScope : IDisposable
    {
        public void Dispose() { }
    }

    public IDisposable EnterTeacherPlan(
        CorrectionOperation operation,
        string reason,
        string schoolYear,
        string cycleCode,
        long actorUserId,
        int timetableId,
        int nextRevision,
        string generationId,
        string? policyJson,
        string expectedOriginalDataJson,
        string expectedDataJson,
        IReadOnlyList<FetTeacherMappingPlanItem> expectedAliases,
        string beforeJson,
        string afterJson) => new NoopScope();

    public IDisposable EnterSectionPlan(
        CorrectionOperation operation,
        string reason,
        string schoolYear,
        string cycleCode,
        long actorUserId,
        int timetableId,
        int nextRevision,
        string generationId,
        string? policyJson,
        string expectedOriginalDataJson,
        string expectedDataJson,
        IReadOnlyList<FetSectionMappingPlanItem> expectedMappings,
        string beforeJson,
        string afterJson) => new NoopScope();

    public void RequireCompleted() { }
}
