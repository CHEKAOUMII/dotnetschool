using Npgsql;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.SettingsMin;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Endpoints;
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
    public void T26RegisteredCodeBlocksForeignFileEvenWhenIdentityCodeIsCleared()
    {
        // The editable identity code was cleared (finding 2): the registry
        // code must still block a file carrying school A's code, instead of
        // downgrading the explicit mismatch to a confirmation prompt.
        SchoolIdentity clearedDestination = SchoolIdentity.Defaults with
        {
            SchoolCode = string.Empty,
            SchoolName = "مدرسة ب التجريبية",
        };

        TenantImportDestinationDecision decision = TenantImportDestinationGuard.Evaluate(
            Stage(metadata: new Dictionary<string, string?> { ["school_code"] = "CODE-A" }),
            clearedDestination,
            registeredSchoolCode: "CODE-B");

        Assert.Equal(TenantImportDestinationStatus.BlockedExplicitMismatch, decision.Status);
        Assert.Equal("CODE-A", decision.FileInstitutionCode);
        Assert.Equal("CODE-B", decision.DestinationInstitutionCode);
    }

    [Fact]
    public void T26RegisteredCodeIgnoresIdentityCodeEditedToMatchForeignFile()
    {
        // The identity code was rewritten to the foreign file's code: trusting
        // it would allow the file, so the registered code must win and block.
        SchoolIdentity editedDestination = SchoolIdentity.Defaults with
        {
            SchoolCode = "CODE-A",
            SchoolName = "مدرسة ب التجريبية",
        };

        TenantImportDestinationDecision decision = TenantImportDestinationGuard.Evaluate(
            Stage(metadata: new Dictionary<string, string?> { ["school_code"] = "CODE-A" }),
            editedDestination,
            registeredSchoolCode: "CODE-B");

        Assert.Equal(TenantImportDestinationStatus.BlockedExplicitMismatch, decision.Status);
    }

    [Fact]
    public void T26RegisteredCodeAllowsOwnFileEvenWhenIdentityCodeDiverges()
    {
        SchoolIdentity driftedDestination = SchoolIdentity.Defaults with
        {
            SchoolCode = "CODE-X",
            SchoolName = "مدرسة ب التجريبية",
        };

        TenantImportDestinationDecision decision = TenantImportDestinationGuard.Evaluate(
            Stage(metadata: new Dictionary<string, string?> { ["school_code"] = "CODE-B" }),
            driftedDestination,
            registeredSchoolCode: "CODE-B");

        Assert.Equal(TenantImportDestinationStatus.Allowed, decision.Status);
        Assert.Equal("CODE-B", decision.DestinationInstitutionCode);
    }

    [Fact]
    public async Task EvaluateAsyncUsesRegisteredCodeFromTenantDestination()
    {
        // Identity store holds the cleared code; the tenant destination row
        // carries the registry code. The hosted guard must block the foreign
        // file even though a confirmed commit would otherwise proceed past a
        // ConfirmationRequired decision.
        var clearedStore = new StubIdentityStore(
            SchoolIdentity.Defaults with { SchoolCode = string.Empty, SchoolName = "مدرسة ب التجريبية" });
        var guard = new TenantImportDestinationGuard(clearedStore, _scope);
        using (_scope.Enter(NewDestination(_tenantB, registeredSchoolCode: "CODE-B")))
        {
            TenantImportDestinationDecision blocked = await guard.EvaluateAsync(
                Stage(metadata: new Dictionary<string, string?> { ["school_code"] = "CODE-A" }));
            Assert.Equal(TenantImportDestinationStatus.BlockedExplicitMismatch, blocked.Status);
            Assert.Equal("CODE-B", blocked.DestinationInstitutionCode);

            TenantImportDestinationDecision allowed = await guard.EvaluateAsync(
                Stage(metadata: new Dictionary<string, string?> { ["school_code"] = "CODE-B" }));
            Assert.Equal(TenantImportDestinationStatus.Allowed, allowed.Status);
        }
    }

    [Fact]
    public void RegisteredSchoolCodeChangeDetectionCoversChangeRemovalAndAllowedEdits()
    {
        Assert.True(CalendarAndSettingsEndpoints.IsRegisteredSchoolCodeChange("CODE-B", "CODE-A"));
        Assert.True(CalendarAndSettingsEndpoints.IsRegisteredSchoolCodeChange("CODE-B", string.Empty));
        Assert.True(CalendarAndSettingsEndpoints.IsRegisteredSchoolCodeChange("CODE-B", null));
        Assert.False(CalendarAndSettingsEndpoints.IsRegisteredSchoolCodeChange("CODE-B", "CODE-B"));
        Assert.False(CalendarAndSettingsEndpoints.IsRegisteredSchoolCodeChange("CODE-B", " code-b "));
        Assert.False(CalendarAndSettingsEndpoints.IsRegisteredSchoolCodeChange(null, "CODE-A"));
        Assert.False(CalendarAndSettingsEndpoints.IsRegisteredSchoolCodeChange("  ", string.Empty));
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

    [Fact]
    public void MatchingCodeWithConsistentSheetNameAndProvisionalOrUnsetDestinationYieldsSuggestionEvidence()
    {
        SchoolIdentity provisional = Destination() with
        {
            SchoolName = "اسم مؤقت",
            IsSchoolNameProvisional = true,
        };
        TenantImportDestinationDecision provisionalDecision = TenantImportDestinationGuard.Evaluate(
            Stage(
                metadata: new Dictionary<string, string?> { ["school_code"] = "CODE-B" },
                rows: [RowWithSheetSchoolAndCode("الثانوية الإعدادية الأمل", "CODE-B")]),
            provisional,
            "CODE-B");

        Assert.Equal(TenantImportDestinationStatus.Allowed, provisionalDecision.Status);
        Assert.True(provisionalDecision.HasMatchingOfficialCode);
        Assert.Equal("الثانوية الإعدادية الأمل", provisionalDecision.ConsistentFileSchoolName);

        SchoolIdentity unset = Destination() with { SchoolName = string.Empty, IsSchoolNameProvisional = false };
        TenantImportDestinationDecision unsetDecision = TenantImportDestinationGuard.Evaluate(
            Stage(
                kind: ImportKind.Grades,
                metadata: new Dictionary<string, string?>
                {
                    ["school_code"] = "CODE-B",
                    ["school_name"] = "الثانوية الإعدادية الأمل",
                }),
            unset,
            "CODE-B");

        Assert.Equal(TenantImportDestinationStatus.Allowed, unsetDecision.Status);
        Assert.True(unsetDecision.HasMatchingOfficialCode);
        Assert.Equal("الثانوية الإعدادية الأمل", unsetDecision.ConsistentFileSchoolName);
    }

    [Fact]
    public void ConfirmedDestinationAllowsMatchedCodeForeignNameWhenEveryNamedSheetCarriesMatchingCode()
    {
        TenantImportDestinationDecision decision = TenantImportDestinationGuard.Evaluate(
            Stage(
                kind: ImportKind.MassarStudents,
                metadata: new Dictionary<string, string?> { ["school_code"] = "CODE-B" },
                rows: [RowWithSheetSchoolAndCode("ثانوية ب الرسمية", "CODE-B")]),
            Destination(),
            "CODE-B");

        Assert.Equal(TenantImportDestinationStatus.Allowed, decision.Status);
        Assert.True(decision.HasMatchingOfficialCode);
        Assert.Equal("ثانوية ب الرسمية", decision.ConsistentFileSchoolName);
    }

    [Fact]
    public void MixedCodesOrConflictingNamesAcrossSheetsRemainBlockedEvenWhenCoverCodeMatches()
    {
        TenantImportDestinationDecision conflictingCodes = TenantImportDestinationGuard.Evaluate(
            Stage(
                metadata: new Dictionary<string, string?> { ["school_code"] = "CODE-B" },
                rows:
                [
                    RowWithSheetSchoolAndCode("مدرسة ب التجريبية", "CODE-B"),
                    RowWithSheetSchoolAndCode("مدرسة أ الأخرى", "CODE-A"),
                ]),
            Destination(),
            "CODE-B");

        Assert.Equal(TenantImportDestinationStatus.BlockedExplicitMismatch, conflictingCodes.Status);
        Assert.True(conflictingCodes.HasConflictingFileEvidence);
        Assert.False(conflictingCodes.HasMatchingOfficialCode);

        TenantImportDestinationDecision conflictingNames = TenantImportDestinationGuard.Evaluate(
            Stage(
                metadata: new Dictionary<string, string?> { ["school_code"] = "CODE-B" },
                rows:
                [
                    RowWithSheetSchoolAndCode("مدرسة ب الأولى", "CODE-B"),
                    RowWithSheetSchoolAndCode("مدرسة ب الثانية", "CODE-B"),
                ]),
            Destination(),
            "CODE-B");

        Assert.Equal(TenantImportDestinationStatus.BlockedExplicitMismatch, conflictingNames.Status);
        Assert.True(conflictingNames.HasConflictingFileEvidence);
        Assert.False(conflictingNames.HasMatchingOfficialCode);
    }

    [Fact]
    public void MissingCodeRequiresConfirmationAndNeverGrantsMatchingOfficialCode()
    {
        SchoolIdentity provisional = Destination() with { SchoolName = "اسم مؤقت", IsSchoolNameProvisional = true };
        TenantImportDestinationDecision decision = TenantImportDestinationGuard.Evaluate(
            Stage(
                metadata: new Dictionary<string, string?> { ["school_name"] = "اسم مؤقت" }),
            provisional,
            "CODE-B");

        Assert.Equal(TenantImportDestinationStatus.ConfirmationRequired, decision.Status);
        Assert.False(decision.HasMatchingOfficialCode);
        Assert.Null(decision.ConsistentFileSchoolName);
    }

    private SchoolIdentity Destination() => _identityStore.Identity;

    private TenantDestination NewDestination(Guid tenantId, string? registeredSchoolCode = null)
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
            DataSource: source)
        {
            RegisteredSchoolCode = registeredSchoolCode,
        };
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

    private static ImportRow RowWithSheetSchoolAndCode(string schoolName, string schoolCode) =>
        new(1, new Dictionary<string, string?>
        {
            ["code"] = "S1",
            ["__sheet_school"] = schoolName,
            ["__sheet_school_code"] = schoolCode,
        });

    internal sealed class StubIdentityStore(SchoolIdentity identity) : ISchoolIdentityStore
    {
        public SchoolIdentity Identity { get; } = identity;

        public Task<SchoolIdentity> GetAsync(CancellationToken ct = default) => Task.FromResult(Identity);

        public Task SaveAsync(SchoolIdentity identity, CancellationToken ct = default) => Task.CompletedTask;
    }
}
