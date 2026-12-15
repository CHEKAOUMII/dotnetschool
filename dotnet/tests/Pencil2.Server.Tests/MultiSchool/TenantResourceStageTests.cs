using Pencil2.Application.ImportCenter;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Batch 07 import-stage isolation (spec T12/T13): a preview staged by school A can
/// only be claimed, released, completed or discarded inside school A; per-tenant
/// stage quotas stop at the tenant boundary while the process-wide platform budget
/// remains as backstop; pending-stage invalidation affects only the current tenant.
/// The legacy single-school store (no accessor) is unchanged.
/// </summary>
public sealed class TenantResourceStageTests
{
    private Guid _currentTenant;
    private readonly Guid _tenantA = Guid.NewGuid();
    private readonly Guid _tenantB = Guid.NewGuid();

    private ImportStageStore CreateStore(ImportStageBudgetOptions? tenantBudget = null)
    {
        _currentTenant = _tenantA;
        return new ImportStageStore(
            tenantAccessor: () => _currentTenant,
            tenantBudget: tenantBudget ?? new ImportStageBudgetOptions(
                MaxLiveStages: 10,
                MaxTotalRows: 100,
                MaxTotalEstimatedBytes: 1_000_000));
    }

    [Fact]
    public void T12StageTokenFromSchoolAIsInvisibleInSchoolBUntilClaimedInA()
    {
        ImportStageStore store = CreateStore();
        _currentTenant = _tenantA;
        ImportStageToken token = store.Register(
            ImportKind.MassarStudents, "a.csv", "a.csv", null, Rows(), Review(), Context());

        _currentTenant = _tenantB;
        ImportStage? foreignClaim = store.Claim(token, out string? foreignError);
        Assert.Null(foreignClaim);
        Assert.Equal(ImportErrorCodes.StageExpired, foreignError);

        // Cross-tenant discard and complete are no-ops: the original stays valid.
        store.Discard(token);
        store.Complete(token);
        Assert.Equal(1, store.GetTenantUsage(_tenantA).LiveStages);
        Assert.Equal(0, store.GetTenantUsage(_tenantB).LiveStages);

        _currentTenant = _tenantA;
        ImportStage? ownClaim = store.Claim(token, out string? ownError);
        Assert.NotNull(ownClaim);
        Assert.Null(ownError);
        Assert.Equal(_tenantA, ownClaim!.TenantId);
        store.Release(token);

        ImportStage? secondClaim = store.Claim(token, out string? secondError);
        Assert.NotNull(secondClaim);
        Assert.Null(secondError);
    }

    [Fact]
    public void T12CompletedTombstoneFromSchoolAIsInvisibleInSchoolB()
    {
        ImportStageStore store = CreateStore();
        _currentTenant = _tenantA;
        ImportStageToken token = store.Register(
            ImportKind.MassarStudents, "a.csv", "a.csv", null, Rows(), Review(), Context());
        Assert.NotNull(store.Claim(token, out _));
        store.Complete(token);

        _currentTenant = _tenantB;
        Assert.Null(store.Claim(token, out string? foreignError));
        Assert.Equal(ImportErrorCodes.StageExpired, foreignError);

        _currentTenant = _tenantA;
        Assert.Null(store.Claim(token, out string? ownError));
        Assert.Equal(ImportErrorCodes.AlreadyCommitted, ownError);
    }

    [Fact]
    public void T13PerTenantStageQuotaStopsSchoolAWithoutBlockingSchoolB()
    {
        ImportStageStore store = CreateStore(new ImportStageBudgetOptions(
            MaxLiveStages: 1,
            MaxTotalRows: 100,
            MaxTotalEstimatedBytes: 1_000_000));

        _currentTenant = _tenantA;
        store.Register(ImportKind.MassarStudents, "a1.csv", "a1.csv", null, Rows(), Review(), Context());
        InvalidOperationException exhausted = Assert.Throws<InvalidOperationException>(() =>
            store.Register(ImportKind.MassarStudents, "a2.csv", "a2.csv", null, Rows(), Review(), Context()));
        Assert.Contains(ImportErrorCodes.StageCapacityExceeded, exhausted.Message, StringComparison.Ordinal);

        _currentTenant = _tenantB;
        ImportStageToken tokenB = store.Register(
            ImportKind.MassarStudents, "b1.csv", "b1.csv", null, Rows(), Review(), Context());
        Assert.NotNull(tokenB);
        Assert.Equal(1, store.GetTenantUsage(_tenantA).LiveStages);
        Assert.Equal(1, store.GetTenantUsage(_tenantB).LiveStages);
        Assert.Equal(2, store.GetUsage().LiveStages);
    }

    [Fact]
    public void T13InvalidatePendingOnlyInvalidatesCurrentTenant()
    {
        ImportStageStore store = CreateStore();
        _currentTenant = _tenantA;
        ImportStageToken tokenA = store.Register(
            ImportKind.MassarStudents, "a.csv", "a.csv", null, Rows(), Review(), Context());
        _currentTenant = _tenantB;
        ImportStageToken tokenB = store.Register(
            ImportKind.MassarStudents, "b.csv", "b.csv", null, Rows(), Review(), Context());

        _currentTenant = _tenantA;
        Assert.Equal(1, store.InvalidatePending());
        Assert.Null(store.Claim(tokenA, out string? errorA));
        Assert.Equal(ImportErrorCodes.StageExpired, errorA);

        _currentTenant = _tenantB;
        ImportStage? claimB = store.Claim(tokenB, out string? errorB);
        Assert.NotNull(claimB);
        Assert.Null(errorB);
    }

    [Fact]
    public void LegacyStoreWithoutTenantBindingKeepsSingleSchoolBehaviour()
    {
        var store = new ImportStageStore();
        ImportStageToken token = store.Register(
            ImportKind.MassarStudents, "a.csv", "a.csv", null, Rows(), Review(), Context());
        ImportStage? claim = store.Claim(token, out string? error);
        Assert.NotNull(claim);
        Assert.Null(error);
        Assert.Null(claim!.TenantId);
        store.Release(token);
        Assert.NotNull(store.Claim(token, out _));
    }

    private static IReadOnlyList<ImportRow> Rows() =>
        [new ImportRow(1, new Dictionary<string, string?> { ["code"] = "S1" })];

    private static ImportReviewReport Review() =>
        new(ImportKind.MassarStudents, "students.csv", 1, 1, [], [], true);

    private static ImportContext Context() => new("2026/2027", "INST1", "collegial", 1);
}
