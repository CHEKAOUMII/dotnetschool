using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.ImportCenter.Fet;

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
            expectedMappings,
            beforeJson,
            afterJson);
    }

    public void RequireCompleted()
    {
        FetMappingCorrectionPlan.RequireCompleted();
    }
}
