using Npgsql;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.SettingsMin;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Tenancy.Resources;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Batch 07 import destination guard (spec T26): a Massar file carrying school A's
/// explicit code/name submitted inside school B is blocked without any commit;
/// a file with no verifiable school evidence requires the authorized confirmation
/// and exposes the destination identity. Decisions are pure evaluations against the
/// destination tenant's own school identity.
/// </summary>
public sealed class TenantImportDestinationGuardTests : IAsyncDisposable
{
    private readonly TenantOperationScope _scope = new();
    private readonly Guid _tenantB = Guid.NewGuid();
    private readonly List<NpgsqlDataSource> _dataSources = [];
    private readonly StubIdentityStore _identityStore = new(
        SchoolIdentity.Defaults with { SchoolCode = "CODE-B", SchoolName = "مدرسة ب التجريبية" });

    public async ValueTask DisposeAsync()
    {
        foreach (NpgsqlDataSource source in _dataSources)
        {
            await source.DisposeAsync();
        }
    }

    [Fact]
    public void T26ExplicitForeignInstitutionCodeIsBlocked()
    {
        TenantImportDestinationDecision decision = TenantImportDestinationGuard.Evaluate(
            Stage(metadata: new Dictionary<string, string?> { ["school_code"] = "CODE-A" }),
            Destination());

        Assert.Equal(TenantImportDestinationStatus.BlockedExplicitMismatch, decision.Status);
        Assert.Equal("CODE-A", decision.FileInstitutionCode);
        Assert.Equal("CODE-B", decision.DestinationInstitutionCode);
    }

    [Fact]
    public void T26MatchingInstitutionCodeIsAllowed()
    {
        TenantImportDestinationDecision decision = TenantImportDestinationGuard.Evaluate(
            Stage(metadata: new Dictionary<string, string?> { ["school_code"] = "CODE-B" }),
            Destination());

        Assert.Equal(TenantImportDestinationStatus.Allowed, decision.Status);
    }

    [Fact]
    public void T26FileWithoutSchoolEvidenceRequiresConfirmationAndShowsDestination()
    {
        TenantImportDestinationDecision decision = TenantImportDestinationGuard.Evaluate(
            Stage(metadata: new Dictionary<string, string?>()),
            Destination());

        Assert.Equal(TenantImportDestinationStatus.ConfirmationRequired, decision.Status);
        Assert.Equal("CODE-B", decision.DestinationInstitutionCode);
        Assert.Equal("مدرسة ب التجريبية", decision.DestinationInstitutionName);
        Assert.Null(decision.FileInstitutionCode);
    }

    [Fact]
    public void T26MatchingHeaderDoesNotOverrideAForeignRosterSheet()
    {
        var stage = Stage(kind: ImportKind.MassarStudents,
            metadata: new Dictionary<string, string?> { ["school_code"] = "CODE-B" },
            rows: [RowWithSheetSchool("مدرسة أ التجريبية")]);
        Assert.Equal(TenantImportDestinationStatus.BlockedExplicitMismatch,
            TenantImportDestinationGuard.Evaluate(stage, Destination()).Status);
    }

    [Fact]
    public void T26ForeignMassarSchoolNameIsBlocked()
    {
        TenantImportDestinationDecision decision = TenantImportDestinationGuard.Evaluate(
            Stage(
                kind: ImportKind.MassarStudents,
                rows: [RowWithSheetSchool("مدرسة أ التجريبية")]),
            Destination());

        Assert.Equal(TenantImportDestinationStatus.BlockedExplicitMismatch, decision.Status);
        Assert.Equal("مدرسة أ التجريبية", decision.FileInstitutionName);
    }

    [Fact]
    public void T26ForeignSchoolNameOnTransferKindRequiresConfirmationNotBlock()
    {
        TenantImportDestinationDecision decision = TenantImportDestinationGuard.Evaluate(
            Stage(
                kind: ImportKind.StudentArrivals,
                rows: [RowWithSheetSchool("مدرسة أ التجريبية")]),
            Destination());

        Assert.Equal(TenantImportDestinationStatus.ConfirmationRequired, decision.Status);
    }

    [Fact]
    public void T26MatchingMassarSchoolNameIsAllowed()
    {
        TenantImportDestinationDecision decision = TenantImportDestinationGuard.Evaluate(
            Stage(
                kind: ImportKind.MassarStudents,
                rows: [RowWithSheetSchool("مدرسة ب التجريبية")]),
            Destination());

        Assert.Equal(TenantImportDestinationStatus.Allowed, decision.Status);
    }

    [Fact]
    public async Task EvaluateAsyncWithoutTenantOperationFailsClosed()
    {
        var guard = new TenantImportDestinationGuard(_identityStore, _scope);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            guard.EvaluateAsync(Stage(metadata: new Dictionary<string, string?> { ["school_code"] = "CODE-B" })));
    }

    [Fact]
    public async Task EvaluateAsyncReadsDestinationFromCurrentTenantIdentity()
    {
        var guard = new TenantImportDestinationGuard(_identityStore, _scope);
        using (_scope.Enter(NewDestination(_tenantB)))
        {
            TenantImportDestinationDecision decision = await guard.EvaluateAsync(
                Stage(metadata: new Dictionary<string, string?> { ["school_code"] = "CODE-A" }));
            Assert.Equal(TenantImportDestinationStatus.BlockedExplicitMismatch, decision.Status);
            Assert.Equal("CODE-B", decision.DestinationInstitutionCode);
        }
    }

    private SchoolIdentity Destination() => _identityStore.Identity;

    private TenantDestination NewDestination(Guid tenantId)
    {
        NpgsqlDataSource source = NpgsqlDataSource.Create(
            $"Host=127.0.0.1;Port=5432;Database=tenant_{tenantId:N};Username=synthetic_app;Password=synthetic-test-password");
        _dataSources.Add(source);
        return new TenantDestination(
            tenantId,
            "cluster-test",
            $"tenant_{tenantId:N}",
            AccessGeneration: 1,
            Revision: 1,
            CredentialVersion: 1,
            DataSource: source);
    }

    private static ImportStage Stage(
        ImportKind kind = ImportKind.MassarStudents,
        IReadOnlyDictionary<string, string?>? metadata = null,
        IReadOnlyList<ImportRow>? rows = null) =>
        new(
            new ImportStageToken(Guid.NewGuid().ToString("N")),
            kind,
            "roster.xlsx",
            string.Empty,
            null,
            rows ?? [new ImportRow(1, new Dictionary<string, string?> { ["code"] = "S1" })],
            new ImportReviewReport(kind, "roster.xlsx", 1, 1, [], [], true),
            new ImportContext("2026/2027", "CODE-B", "collegial", 7),
            DateTimeOffset.MaxValue,
            ImportStageStatus.Pending,
            metadata,
            ContextRevision: 0,
            TenantId: Guid.NewGuid());

    private static ImportRow RowWithSheetSchool(string schoolName) =>
        new(1, new Dictionary<string, string?>
        {
            ["code"] = "S1",
            ["__sheet_school"] = schoolName,
        });

    internal sealed class StubIdentityStore(SchoolIdentity identity) : ISchoolIdentityStore
    {
        public SchoolIdentity Identity { get; } = identity;

        public Task<SchoolIdentity> GetAsync(CancellationToken ct = default) => Task.FromResult(Identity);

        public Task SaveAsync(SchoolIdentity identity, CancellationToken ct = default) => Task.CompletedTask;
    }
}
