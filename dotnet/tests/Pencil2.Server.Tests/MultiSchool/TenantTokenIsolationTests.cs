using Microsoft.Extensions.Options;
using Npgsql;
using Pencil2.Application.Auth;
using Pencil2.Application.Issuance;
using Pencil2.Contracts;
using Pencil2.Domain.Common;
using Pencil2.Domain.Issuance;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Security;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Batch 07 correction/preview isolation (spec T12): tokens minted for school A are
/// refused inside school B even when user, session hash, cycle and year values are
/// identical, and the refused cross-tenant attempt does not consume the original
/// token. Without a tenant scope the single-school behaviour is unchanged.
/// </summary>
public sealed class TenantTokenIsolationTests : IAsyncDisposable
{
    private static readonly DateTimeOffset IssuedAt = new(2026, 12, 13, 8, 0, 0, TimeSpan.Zero);

    private readonly TenantOperationScope _scope = new();
    private readonly Guid _tenantA = Guid.NewGuid();
    private readonly Guid _tenantB = Guid.NewGuid();
    private readonly List<NpgsqlDataSource> _dataSources = [];

    public async ValueTask DisposeAsync()
    {
        foreach (NpgsqlDataSource source in _dataSources)
        {
            await source.DisposeAsync();
        }
    }

    [Fact]
    public void T12CalculationPreviewFromSchoolAIsRejectedInSchoolBAndStaysValidInA()
    {
        var clock = new MutableClock(IssuedAt);
        var service = new CalculationPreviewTokenService(
            clock, Options.Create(new ServerOptions { CorrectionSigningKey = "unit-test-signing-key" }), _scope);
        ServerRequestContext context = CreateRequestContext();
        AcademicGradingSnapshot snapshot = CreateSnapshot();
        CalculationIssuanceRecord record = CreateRecord(snapshot);

        string token;
        using (EnterTenant(_tenantA))
        {
            (token, _) = service.Issue(context, snapshot, snapshot.StudentCode);
        }

        using (EnterTenant(_tenantB))
        {
            BusinessRuleException ex = Assert.Throws<BusinessRuleException>(
                () => service.Validate(token, context, record));
            Assert.Equal(CalculationPreviewTokenService.PreviewMismatchCode, ex.Code);
        }

        using (EnterTenant(_tenantA))
        {
            // The refused B attempt did not burn the A token.
            service.Validate(token, context, record);
        }
    }

    [Fact]
    public void CalculationPreviewWithoutTenantScopeKeepsSingleSchoolBehaviour()
    {
        var clock = new MutableClock(IssuedAt);
        var service = new CalculationPreviewTokenService(
            clock, Options.Create(new ServerOptions { CorrectionSigningKey = "unit-test-signing-key" }));
        ServerRequestContext context = CreateRequestContext();
        AcademicGradingSnapshot snapshot = CreateSnapshot();

        (string token, _) = service.Issue(context, snapshot, snapshot.StudentCode);
        service.Validate(token, context, CreateRecord(snapshot));
    }

    [Fact]
    public async Task T12ConfirmedCorrectionFromSchoolAIsRejectedInSchoolBAndStaysValidInA()
    {
        var clock = new MutableClock(IssuedAt);
        var accessor = new ServerRequestContextAccessor();
        var session = new StubCorrectionSession();
        var service = new ServerCorrectionTokenService(
            session,
            accessor,
            clock,
            Options.Create(new ServerOptions { CorrectionSigningKey = "unit-test-signing-key" }),
            _scope);
        var operation = new CorrectionOperation(
            Name: "grades.correction",
            SchoolYear: "2025/2026",
            CycleCode: "collegial",
            Capability: Capability.GradesWrite,
            Target: new CorrectionTarget("Grade", "student-100"));

        using var requestScope = accessor.BeginScope(CreateRequestContext(selectedYear: "2025/2026"));
        string token;
        using (EnterTenant(_tenantA))
        {
            token = service.Prepare(operation, "Synthetic correction reason.").Token;
        }

        bool actionRan = false;
        using (EnterTenant(_tenantB))
        {
            BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
                service.ExecuteWithConfirmedCorrectionAsync(
                    new ConfirmedCorrectionEnvelope(token, "Synthetic correction reason."),
                    operation,
                    token2 =>
                    {
                        actionRan = true;
                        return Task.FromResult(1);
                    }));
            Assert.Equal("CORRECTION_TOKEN_MISMATCH", ex.Code);
        }

        Assert.False(actionRan);

        using (EnterTenant(_tenantA))
        {
            int result = await service.ExecuteWithConfirmedCorrectionAsync(
                new ConfirmedCorrectionEnvelope(token, "Synthetic correction reason."),
                operation,
                token2 =>
                {
                    actionRan = true;
                    return Task.FromResult(42);
                });
            Assert.Equal(42, result);
        }

        Assert.True(actionRan);
    }

    private IDisposable EnterTenant(Guid tenantId) => _scope.Enter(NewDestination(tenantId));

    private TenantDestination NewDestination(Guid tenantId)
    {
        NpgsqlDataSource source = NpgsqlDataSource.Create(
            $"Host=127.0.0.1;Port=5432;Database=tenant_{tenantId:N};Username=synthetic_app;Password=synthetic-test-password");
        _dataSources.Add(source);
        return new TenantDestination(
            tenantId,
            "cluster-test",
            $"tenant_{tenantId:N}",
            AccessGeneration: 7,
            Revision: 3,
            CredentialVersion: 2,
            DataSource: source);
    }

    private static ServerRequestContext CreateRequestContext(string selectedYear = "2026/2027") =>
        new(
            new OpaqueSessionRecord(
                TokenHash: "SESSION-HASH",
                UserId: 7,
                UserName: "directeur",
                Email: null,
                Role: "directeur",
                AllowedCycles: ["collegial"],
                LoginGeneration: 1,
                CreatedAtUtc: IssuedAt.AddHours(-1),
                AbsoluteExpiresAtUtc: IssuedAt.AddHours(12),
                SlidingExpiresAtUtc: IssuedAt.AddMinutes(30)),
            ActiveCycleCode: "collegial",
            SelectedSchoolYear: selectedYear,
            OperationId: null);

    private static AcademicGradingSnapshot CreateSnapshot() => new(
        DocumentSchoolYear: "2026/2027",
        DataSchoolYear: "2026/2027",
        CycleCode: "collegial",
        StudentCode: "STU-1AC-001",
        StudentName: "Synthetic Student",
        RuleSetId: 11,
        RuleRevision: 3,
        Algorithm: "weighted-v1",
        ReferenceDate: "2026-09-01",
        ReferenceDateSource: "calculation",
        ReferenceDateLabel: "Synthetic reference",
        GeneralAverage: 12.5,
        Term1Average: 12.0,
        Term2Average: 13.0,
        SubjectCount: 1,
        SubjectAverages: new Dictionary<string, double> { ["Mathematics"] = 12.5 },
        PassingText: "ناجح",
        Mention: null,
        IsBlank: false,
        IsLegacy: false,
        Incomplete: false,
        OfficialExportBlocked: false,
        MetadataStatus: "complete",
        MetadataCode: null,
        StudentId: 42,
        IsProvisional: false);

    private static CalculationIssuanceRecord CreateRecord(AcademicGradingSnapshot snapshot)
    {
        (string json, string hash) = AcademicGradingSnapshot.SerializeAndHash(snapshot);
        return new CalculationIssuanceRecord
        {
            IssuanceKey = $"ISS-UNIT-{Guid.NewGuid():N}",
            DocumentSchoolYear = snapshot.DocumentSchoolYear,
            DataSchoolYear = snapshot.DataSchoolYear,
            CycleCode = snapshot.CycleCode,
            StudentCode = snapshot.StudentCode,
            StudentId = snapshot.StudentId,
            StudentName = snapshot.StudentName,
            RuleSetId = snapshot.RuleSetId,
            RuleRevision = snapshot.RuleRevision,
            Algorithm = snapshot.Algorithm,
            ReferenceDate = snapshot.ReferenceDate is { } referenceDate
                ? DateOnly.ParseExact(referenceDate, "yyyy-MM-dd")
                : null,
            ReferenceDateSource = snapshot.ReferenceDateSource,
            ReferenceDateLabel = snapshot.ReferenceDateLabel,
            Status = CalculationIssuanceStatus.Prepared,
            IsBlank = snapshot.IsBlank,
            IsLegacy = snapshot.IsLegacy,
            IsProvisional = snapshot.IsProvisional ?? snapshot.Incomplete,
            GeneralAverage = snapshot.GeneralAverage,
            Term1Average = snapshot.Term1Average,
            Term2Average = snapshot.Term2Average,
            PassingText = snapshot.PassingText,
            Mention = snapshot.Mention,
            GradingSnapshotJson = json,
            GradingSnapshotHash = hash,
            ActorUserId = "7",
            ActorName = "directeur",
            PreparedAt = IssuedAt.UtcDateTime,
        };
    }

    private sealed class MutableClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    /// <summary>Directeur actor pinned to the historical 2025/2026 session year.</summary>
    internal sealed class StubCorrectionSession : ICorrectionSession
    {
        public ActorContext Current => new(
            7,
            "collegial",
            new HashSet<string>(StringComparer.Ordinal) { "directeur" },
            "directeur");

        public CorrectionSessionStamp CorrectionStamp => new(1, 1, "2025/2026");
    }
}
