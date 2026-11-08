using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.ImportCenter.Fet;
using Pencil2.Infrastructure.Data.StageRules;

namespace Pencil2.Infrastructure.Data;

public sealed class EfFetMappingCorrectionPlanScope : IFetMappingCorrectionPlanScope
{
    private readonly AmbientDbScope _ambientScope;

    public EfFetMappingCorrectionPlanScope(AmbientDbScope ambientScope)
    {
        ArgumentNullException.ThrowIfNull(ambientScope);
        _ambientScope = ambientScope;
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
        DateTime expectedTimetableUpdatedAt,
        IReadOnlyList<FetTeacherMappingPlanItem> expectedAliases,
        string beforeJson,
        string afterJson)
    {
        using DbContextLease lease = _ambientScope.Lease();
        Pencil2DbContext context = lease.Context;
        int expectedRevision = nextRevision - 1;

        return FetMappingCorrectionPlan.EnterTeacherPlan(
            context,
            operation,
            reason,
            schoolYear,
            cycleCode,
            actorUserId,
            timetableId,
            expectedRevision,
            nextRevision,
            generationId,
            policyJson,
            expectedOriginalDataJson,
            expectedDataJson,
            expectedTimetableUpdatedAt,
            expectedAliases,
            beforeJson,
            afterJson);
    }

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
        DateTime expectedTimetableUpdatedAt,
        IReadOnlyList<FetSectionMappingPlanItem> expectedMappings,
        string beforeJson,
        string afterJson)
    {
        using DbContextLease lease = _ambientScope.Lease();
        Pencil2DbContext context = lease.Context;
        int expectedRevision = nextRevision - 1;

        return FetMappingCorrectionPlan.EnterSectionPlan(
            context,
            operation,
            reason,
            schoolYear,
            cycleCode,
            actorUserId,
            timetableId,
            expectedRevision,
            nextRevision,
            generationId,
            policyJson,
            expectedOriginalDataJson,
            expectedDataJson,
            expectedTimetableUpdatedAt,
            expectedMappings,
            beforeJson,
            afterJson);
    }

    public async Task ExecuteAtomicallyAsync(Func<Task> operation, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(operation);
        await using DbContextLease lease = _ambientScope.Lease();
        await RuleRevisionPublisher.InTransactionAsync(lease.Context, async () =>
        {
            await operation().ConfigureAwait(false);
            return true;
        }, ct).ConfigureAwait(false);
    }

    public Task RequireCompletedAsync(CancellationToken ct) => FetMappingCorrectionPlan.RequireCompletedAsync(ct);
}
