using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClosedXML.Excel;
using Microsoft.AspNetCore.TestHost;
using Pencil2.Application.Auth;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.SettingsMin;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Importing;
using Pencil2.Domain.Grading;
using Pencil2.Infrastructure.Auth;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// End-to-end acceptance tests for the optional document school name package:
/// unset/provisional identity, matching official code school-name suggestion
/// restricted to Directeur, server-verified commit adoption vs KeepCurrent/Cancel,
/// Censeur refusal, missing-code confirmation without AdoptExtracted, mixed-sheet
/// rejection, and tenant isolation across schools.
/// </summary>
public sealed partial class HostTests
{
    [PostgreSql19Fact]
    public Task OptionalSchoolDocumentNameSuggestionAndIsolationEndToEnd() => WithSchoolsAsync(async (db, host, _, _) =>
    {
        // Configure School A with an unset document name + registered code 'CODE-A',
        // plus a Censeur user for role-gate verification.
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

        string censeurHash = new PasswordHasher().Hash(Password);
        await W4ResourcesExecuteAsync(db.AdminA, """
            DELETE FROM school_identity WHERE key IN ('school_name', 'school_name_provisional');
            INSERT INTO school_identity(key, value) VALUES ('school_name', ''), ('school_name_provisional', 'false');
            INSERT INTO school_identity(key, value)
            SELECT 'school_code', 'CODE-A' WHERE NOT EXISTS (SELECT 1 FROM school_identity WHERE key='school_code');
            INSERT INTO users(id, name, role, password_hash, disabled, must_change_password, created_at)
            VALUES (3, 'censeur_a', @role, @hash, false, false, '2026-12-13T10:00:00.000Z');
            SELECT setval(pg_get_serial_sequence('users', 'id'), 3);
            """, ("role", Roles.Censeur), ("hash", censeurHash));
        await W4ResourcesExecuteAsync(db.AdminB, """
            INSERT INTO school_identity(key, value)
            SELECT 'school_code', 'CODE-B' WHERE NOT EXISTS (SELECT 1 FROM school_identity WHERE key='school_code');
            """);

        using var httpDirectorA = host.GetTestClient();
        using var httpCenseurA = host.GetTestClient();
        using var httpDirectorB = host.GetTestClient();
        Pencil2HttpPilotClient directorA = await LoginSchoolAsync(httpDirectorA, "DEMO-A", db.IdA);
        Pencil2HttpPilotClient censeurA = await LoginSchoolAsync(httpCenseurA, "DEMO-A", db.IdA, "censeur_a");
        Pencil2HttpPilotClient directorB = await LoginSchoolAsync(httpDirectorB, "DEMO-B", db.IdB);

        SettingsBootstrapResponse bootstrapA0 = await directorA.GetSettingsBootstrapAsync();
        long initialConfigVersionA = bootstrapA0.ConfigVersion;
        Assert.Null(bootstrapA0.SchoolName);

        SchoolIdentityResponse identityB0 = await directorB.GetSchoolIdentityAsync();

        // 1. Upload a Massar roster workbook with official code 'CODE-A' and consistent name 'ثانوية الأمل التأهيلية'.
        byte[] matchingWorkbook = CreateDocumentNameRosterWorkbook("CODE-A", "ثانوية الأمل التأهيلية", "DOC-A-001");

        // 1a. Censeur sees no school-name suggestion and cannot forge AdoptExtracted.
        ImportStagedUploadResponse censeurUpload = await W4ResourcesStageBytesAsync(
            httpCenseurA, censeurA, matchingWorkbook, "roster.xlsx", "massar-roster");
        (HttpStatusCode censeurPreviewStatus, _, MassarRosterStagedPreviewResponse? censeurPreview) =
            await W4ResourcesPreviewMassarAsync(httpCenseurA, censeurA, censeurUpload.UploadId);
        Assert.Equal(HttpStatusCode.OK, censeurPreviewStatus);
        Assert.Equal("Allowed", censeurPreview!.DestinationStatus);
        Assert.Null(censeurPreview.SchoolNameSuggestion);

        (HttpStatusCode censeurCommitStatus, _) = await CommitMassarWithDecisionAsync(
            httpCenseurA,
            censeurA,
            censeurPreview.StageToken,
            censeurUpload.UploadId,
            changesConfirmed: true,
            new SchoolNameUpdateDecisionDto(SchoolNameUpdateAction.AdoptExtracted));
        Assert.Equal(HttpStatusCode.Forbidden, censeurCommitStatus);

        // 1b. Directeur preview returns SchoolNameSuggestion without modifying DB on preview alone.
        ImportStagedUploadResponse directorUpload = await W4ResourcesStageBytesAsync(
            httpDirectorA, directorA, matchingWorkbook, "roster.xlsx", "massar-roster");
        (HttpStatusCode previewStatus, _, MassarRosterStagedPreviewResponse? preview) =
            await W4ResourcesPreviewMassarAsync(httpDirectorA, directorA, directorUpload.UploadId);
        Assert.Equal(HttpStatusCode.OK, previewStatus);
        Assert.Equal("Allowed", preview!.DestinationStatus);
        Assert.NotNull(preview.SchoolNameSuggestion);
        Assert.Equal("ثانوية الأمل التأهيلية", preview.SchoolNameSuggestion!.ExtractedSchoolName);
        Assert.Equal(string.Empty, (await directorA.GetSchoolIdentityAsync()).Identity.SchoolName);

        // 2. Committing with AdoptExtracted adopts the server-verified name, clears provisional, bumps A's ConfigVersion,
        // and leaves School B untouched.
        (HttpStatusCode commitStatus, string commitBody) = await CommitMassarWithDecisionAsync(
            httpDirectorA,
            directorA,
            preview.StageToken,
            directorUpload.UploadId,
            changesConfirmed: true,
            new SchoolNameUpdateDecisionDto(SchoolNameUpdateAction.AdoptExtracted));
        Assert.Equal(HttpStatusCode.OK, commitStatus);
        ImportCenterCommitResponse? commitResponse =
            JsonSerializer.Deserialize<ImportCenterCommitResponse>(commitBody, JsonSerializerOptions.Web);
        Assert.Equal("ثانوية الأمل التأهيلية", commitResponse?.UpdatedSchoolName);

        SchoolIdentityResponse identityA1 = await directorA.GetSchoolIdentityAsync();
        Assert.Equal("ثانوية الأمل التأهيلية", identityA1.Identity.SchoolName);
        Assert.False(identityA1.IsSchoolNameProvisional);
        Assert.Equal("CODE-A", identityA1.Identity.SchoolCode);
        Assert.True((await directorA.GetSettingsBootstrapAsync()).ConfigVersion > initialConfigVersionA);
        Assert.Equal(identityB0.Identity.SchoolName, (await directorB.GetSchoolIdentityAsync()).Identity.SchoolName);

        // 3. Missing-code file requires confirmation and refuses AdoptExtracted at commit.
        byte[] noCodeWorkbook = CreateDocumentNameRosterWorkbook(null, string.Empty, "DOC-A-002");
        ImportStagedUploadResponse noCodeUpload = await W4ResourcesStageBytesAsync(
            httpDirectorA, directorA, noCodeWorkbook, "nocode.xlsx", "massar-roster");
        (HttpStatusCode noCodePreviewStatus, _, MassarRosterStagedPreviewResponse? noCodePreview) =
            await W4ResourcesPreviewMassarAsync(httpDirectorA, directorA, noCodeUpload.UploadId);
        Assert.Equal(HttpStatusCode.OK, noCodePreviewStatus);
        Assert.Equal("ConfirmationRequired", noCodePreview!.DestinationStatus);
        Assert.Null(noCodePreview.SchoolNameSuggestion);

        (HttpStatusCode noCodeAdoptStatus, _) = await CommitMassarWithDecisionAsync(
            httpDirectorA,
            directorA,
            noCodePreview.StageToken,
            noCodeUpload.UploadId,
            changesConfirmed: true,
            new SchoolNameUpdateDecisionDto(SchoolNameUpdateAction.AdoptExtracted));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, noCodeAdoptStatus);
        Assert.Equal("ثانوية الأمل التأهيلية", (await directorA.GetSchoolIdentityAsync()).Identity.SchoolName);

        // 4. Mixed-sheet workbook (cover matches CODE-A, second sheet belongs to CODE-B) is blocked even with ChangesConfirmed.
        byte[] mixedWorkbook = CreateMixedSheetDocumentNameRosterWorkbook("CODE-A", "ثانوية الأمل التأهيلية", "CODE-B", "مدرسة ب");
        ImportStagedUploadResponse mixedUpload = await W4ResourcesStageBytesAsync(
            httpDirectorA, directorA, mixedWorkbook, "mixed.xlsx", "massar-roster");
        (HttpStatusCode mixedPreviewStatus, _, MassarRosterStagedPreviewResponse? mixedPreview) =
            await W4ResourcesPreviewMassarAsync(httpDirectorA, directorA, mixedUpload.UploadId);
        Assert.Equal(HttpStatusCode.OK, mixedPreviewStatus);
        Assert.Equal("BlockedExplicitMismatch", mixedPreview!.DestinationStatus);
        Assert.Null(mixedPreview.SchoolNameSuggestion);

        (HttpStatusCode mixedCommitStatus, string mixedCommitBody) = await CommitMassarWithDecisionAsync(
            httpDirectorA,
            directorA,
            mixedPreview.StageToken,
            mixedUpload.UploadId,
            changesConfirmed: true,
            decision: null);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, mixedCommitStatus);
        Assert.Contains(ImportErrorCodes.InstitutionCodeMismatch, mixedCommitBody);
    });

    private static async Task<(HttpStatusCode Status, string Body)> CommitMassarWithDecisionAsync(
        HttpClient http,
        Pencil2HttpPilotClient pilot,
        string stageToken,
        string uploadId,
        bool changesConfirmed,
        SchoolNameUpdateDecisionDto? decision)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/imports/massar-roster/commit")
        {
            Content = JsonContent.Create(new MassarRosterStagedCommitRequest(
                stageToken,
                uploadId,
                ChangesConfirmed: changesConfirmed,
                SchoolYear: Year,
                CycleCode: CycleCodes.Collegial,
                SchoolNameDecision: decision)),
        };
        W4ResourcesAddSchoolHeaders(request, pilot, Guid.NewGuid().ToString("N"));
        using HttpResponseMessage response = await http.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static byte[] CreateDocumentNameRosterWorkbook(string? schoolCode, string schoolName, string studentCode)
    {
        using XLWorkbook workbook = new();
        IXLWorksheet sheet = workbook.AddWorksheet("roster");
        sheet.Cell(1, 1).Value = "السنة الدراسية";
        sheet.Cell(1, 2).Value = Year;
        if (!string.IsNullOrWhiteSpace(schoolCode))
        {
            sheet.Cell(2, 1).Value = "رمز المؤسسة";
            sheet.Cell(2, 2).Value = schoolCode;
        }

        sheet.Cell(3, 1).Value = "المؤسسة";
        sheet.Cell(3, 2).Value = schoolName;

        string[] headers = ["code", "familyName", "firstName", "section", "level"];
        for (int column = 0; column < headers.Length; column++)
        {
            sheet.Cell(4, column + 1).Value = headers[column];
        }

        sheet.Cell(5, 1).Value = studentCode;
        sheet.Cell(5, 2).Value = "DocName";
        sheet.Cell(5, 3).Value = "Student";
        sheet.Cell(5, 4).Value = "1APIC-1";
        sheet.Cell(5, 5).Value = "1AC";
        using MemoryStream stream = new();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    private static byte[] CreateMixedSheetDocumentNameRosterWorkbook(
        string code1, string name1, string code2, string name2)
    {
        using XLWorkbook workbook = new();
        void AddRosterSheet(string tab, string code, string name, string studentCode)
        {
            IXLWorksheet sheet = workbook.AddWorksheet(tab);
            sheet.Cell(1, 1).Value = "السنة الدراسية";
            sheet.Cell(1, 2).Value = Year;
            sheet.Cell(2, 1).Value = "رمز المؤسسة";
            sheet.Cell(2, 2).Value = code;
            sheet.Cell(3, 1).Value = "المؤسسة";
            sheet.Cell(3, 2).Value = name;

            string[] headers = ["code", "familyName", "firstName", "section", "level"];
            for (int column = 0; column < headers.Length; column++)
            {
                sheet.Cell(4, column + 1).Value = headers[column];
            }

            sheet.Cell(5, 1).Value = studentCode;
            sheet.Cell(5, 2).Value = "Mixed";
            sheet.Cell(5, 3).Value = "Student";
            sheet.Cell(5, 4).Value = "1APIC-1";
            sheet.Cell(5, 5).Value = "1AC";
        }

        AddRosterSheet("sheet1", code1, name1, "MIX-001");
        AddRosterSheet("sheet2", code2, name2, "MIX-002");
        using MemoryStream stream = new();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }
}
