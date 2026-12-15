using System.Net;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.SettingsMin;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Server.Tenancy;
using Pencil2.Server.Tenancy.Resources;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Finding 2 regression (official school code drift): when the central
/// registry carries a school code, the generic identity save cannot change or
/// clear it, ordinary edits with the registered code intact still save, and
/// the tenant import destination check keeps blocking a foreign file after
/// the editable identity code was cleared directly in the tenant database —
/// including a commit sent with ChangesConfirmed.
/// </summary>
public sealed partial class HostTests
{
    [PostgreSql19Fact]
    public Task RegisteredSchoolCodeDriftIsRefusedAndConfirmedForeignImportIsBlocked() => WithSchoolsAsync(async (db, host, _, _) =>
    {
        await W4ResourcesExecuteAsync(db.RegistryAdmin, """
            UPDATE registry.tenants
            SET school_code_normalized = 'CODE-A', school_code_verified_at = now()
            WHERE tenant_id = @tenant_id
            """, ("tenant_id", db.IdA));
        await W4ResourcesExecuteAsync(db.RegistryAdmin, """
            UPDATE registry.tenants
            SET school_code_normalized = 'CODE-B', school_code_verified_at = now()
            WHERE tenant_id = @tenant_id
            """, ("tenant_id", db.IdB));
        await W4ResourcesExecuteAsync(db.AdminA, """
            INSERT INTO school_identity(key,value)
            SELECT 'school_code','CODE-A' WHERE NOT EXISTS (SELECT 1 FROM school_identity WHERE key='school_code')
            """);
        await W4ResourcesExecuteAsync(db.AdminB, """
            INSERT INTO school_identity(key,value)
            SELECT 'school_code','CODE-B' WHERE NOT EXISTS (SELECT 1 FROM school_identity WHERE key='school_code')
            """);

        using var httpA = host.GetTestClient();
        var pilotA = await LoginSchoolAsync(httpA, "DEMO-A", db.IdA);

        SchoolIdentityResponse identity = await pilotA.GetSchoolIdentityAsync();
        Assert.True(identity.IsSchoolCodeReadOnly);
        Assert.Equal("CODE-A", identity.RegisteredSchoolCode);
        Assert.Equal("CODE-A", identity.Identity.SchoolCode);

        SchoolIdentitySaveCommand Command(string code, string name)
        {
            SchoolIdentity existing = identity.Identity;
            return new SchoolIdentitySaveCommand
            {
                Country = existing.Country,
                Ministry = existing.Ministry,
                Academy = existing.Academy,
                Directorate = existing.Directorate,
                SchoolName = name,
                SchoolCode = code,
                DirectorName = existing.DirectorName,
                DirectorTitle = existing.DirectorTitle,
                City = existing.City,
                Commune = existing.Commune,
                FooterText = existing.FooterText,
                MinistryLogoBase64 = existing.MinistryLogoBase64,
                MinistryLogoScale = existing.MinistryLogoScale,
                LogoBase64 = existing.LogoBase64,
                LogoScale = existing.LogoScale,
                SealBase64 = existing.SealBase64,
                SealScale = existing.SealScale,
            };
        }

        // Ordinary allowed edit: unrelated fields change, registered code intact.
        string updatedName = NameA + " المحدثة";
        SchoolIdentityResponse saved = await pilotA.SaveSchoolIdentityAsync(
            new SchoolIdentityUpdateRequest(identity.Revision, Command("CODE-A", updatedName)),
            "regcode-allowed-edit");
        Assert.Equal(updatedName, saved.Identity.SchoolName);
        Assert.Equal("CODE-A", saved.Identity.SchoolCode);
        Assert.True(saved.IsSchoolCodeReadOnly);

        // Removal through the generic save is refused and persists nothing.
        Pencil2ApiException removal = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            pilotA.SaveSchoolIdentityAsync(
                new SchoolIdentityUpdateRequest(saved.Revision, Command(string.Empty, updatedName)),
                "regcode-remove"));
        Assert.Equal(HttpStatusCode.Conflict, removal.StatusCode);
        Assert.Equal(SchoolIdentityService.RegisteredSchoolCodeErrorCode, removal.ErrorCode);

        // Changing the code to another school's code is refused the same way.
        Pencil2ApiException change = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            pilotA.SaveSchoolIdentityAsync(
                new SchoolIdentityUpdateRequest(saved.Revision, Command("CODE-B", updatedName)),
                "regcode-change"));
        Assert.Equal(HttpStatusCode.Conflict, change.StatusCode);
        Assert.Equal(SchoolIdentityService.RegisteredSchoolCodeErrorCode, change.ErrorCode);

        SchoolIdentityResponse afterRefusals = await pilotA.GetSchoolIdentityAsync();
        Assert.Equal(updatedName, afterRefusals.Identity.SchoolName);
        Assert.Equal("CODE-A", afterRefusals.Identity.SchoolCode);

        // Simulate pre-fix drift applied directly to the tenant database: the
        // editable identity code no longer matches the registry. The import
        // destination check must still trust the registry, not this row.
        await W4ResourcesExecuteAsync(db.AdminA,
            "UPDATE school_identity SET value = '' WHERE key = 'school_code'");

        Assert.Equal("CODE-A", (await pilotA.GetSchoolIdentityAsync()).Identity.SchoolCode);
        Assert.Equal("CODE-A", (await pilotA.GetSettingsBootstrapAsync()).SchoolCode);

        var operations = host.Services.GetRequiredService<TenantOperations>();
        var guard = host.Services.GetRequiredService<TenantImportDestinationGuard>();
        TenantImportDestinationDecision blocked = await operations.RunAsync("DEMO-A", ct =>
            guard.EvaluateAsync(W4ResourcesGuardStage(new Dictionary<string, string?> { ["school_code"] = "CODE-B" }), ct),
            CancellationToken.None);
        Assert.Equal(TenantImportDestinationStatus.BlockedExplicitMismatch, blocked.Status);
        Assert.Equal("CODE-B", blocked.FileInstitutionCode);
        Assert.Equal("CODE-A", blocked.DestinationInstitutionCode);

        TenantImportDestinationDecision allowed = await operations.RunAsync("DEMO-A", ct =>
            guard.EvaluateAsync(W4ResourcesGuardStage(new Dictionary<string, string?> { ["school_code"] = "CODE-A" }), ct),
            CancellationToken.None);
        Assert.Equal(TenantImportDestinationStatus.Allowed, allowed.Status);

        // A confirmed commit of a foreign roster is still refused after the
        // drift, and changes no rows in school A.
        ImportStagedUploadResponse foreignUpload = await W4ResourcesStageBytesAsync(
            httpA, pilotA, W4ResourcesCreateRosterWorkbook(NameB, "W4-REGCODE-FOREIGN-001"), "roster.xlsx", "massar-roster");
        (HttpStatusCode foreignPreviewStatus, _, MassarRosterStagedPreviewResponse? foreignPreview) =
            await W4ResourcesPreviewMassarAsync(httpA, pilotA, foreignUpload.UploadId);
        Assert.Equal(HttpStatusCode.OK, foreignPreviewStatus);
        (HttpStatusCode foreignCommitStatus, string foreignCommitBody) = await W4ResourcesCommitMassarAsync(
            httpA, pilotA, foreignPreview!.StageToken, foreignUpload.UploadId, changesConfirmed: true);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, foreignCommitStatus);
        Assert.Contains(ImportErrorCodes.InstitutionCodeMismatch, foreignCommitBody);
        await W4ResourcesAssertStageClaimableAsync(host, "DEMO-A", db.IdA, foreignPreview.StageToken);
        Assert.Equal(0L, await W4ResourcesCountAsync(db.AdminA,
            "SELECT count(*) FROM students WHERE code = 'W4-REGCODE-FOREIGN-001'"));
    });
}
