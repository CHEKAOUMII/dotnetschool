using System.Globalization;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Issuance;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Issuance;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class StudentProfileCalculationPreviewTests(
    Pencil2ServerTestFactory factory) : IClassFixture<Pencil2ServerTestFactory>
{
    private const string AppVersion = "0.1.0";

    [Fact]
    public async Task FullProfileIssuesPreviewTokenAndPrepareWithTokenPersistsAppendOnlyIssuance()
    {
        HttpClient http = factory.CreateClient();
        string sessionToken = await LoginAsync(http);
        StudentProfileFullHttpClient client = new(http);
        StudentProfileFullCallScope scope =
            new(sessionToken, CycleCodes.Collegial, factory.CurrentSchoolYear, AppVersion);

        StudentProfileFullResponse response = await client.GetProfileAsync(
            Pencil2ServerTestFactory.CollegialStudent1Code, factory.CurrentSchoolYear, null, scope);

        Assert.False(string.IsNullOrWhiteSpace(response.PreviewToken));
        Assert.NotNull(response.PreviewExpiresAtUtc);
        DateTimeOffset expiresAtUtc = response.PreviewExpiresAtUtc!.Value;
        Assert.True(expiresAtUtc > DateTimeOffset.UtcNow.AddMinutes(14));
        Assert.True(expiresAtUtc <= DateTimeOffset.UtcNow.AddMinutes(15).AddSeconds(30));

        CalculationIssuanceRecord record = BuildRecord(response, NewKey());
        string canonicalSnapshot = record.GradingSnapshotJson;
        record.GradingSnapshotJson += "\n";
        CalculationIssuanceRecord prepared = await client.PrepareIssuanceAsync(
            new StudentProfilePrepareIssuanceRequest(record, response.PreviewToken!),
            scope,
            NewOperationId());

        Assert.True(prepared.Id > 0);
        Assert.Equal(CalculationIssuanceStatus.Prepared, prepared.Status);
        Assert.Equal(record.IssuanceKey, prepared.IssuanceKey);
        Assert.Equal(canonicalSnapshot, prepared.GradingSnapshotJson);
        Assert.Equal(
            factory.PrincipalUserId.ToString(CultureInfo.InvariantCulture),
            prepared.ActorUserId);

        // A second append-only preparation from the same authenticated preview
        // within its lifetime remains possible (a fresh print preparation).
        CalculationIssuanceRecord secondRecord = BuildRecord(response, NewKey());
        CalculationIssuanceRecord secondPrepared = await client.PrepareIssuanceAsync(
            new StudentProfilePrepareIssuanceRequest(secondRecord, response.PreviewToken!),
            scope,
            NewOperationId());
        Assert.True(secondPrepared.Id > prepared.Id);

        IReadOnlyList<CalculationIssuanceRecord> history = await client.ListIssuancesAsync(
            Pencil2ServerTestFactory.CollegialStudent1Code, factory.CurrentSchoolYear, scope);
        Assert.Contains(history, row => row.IssuanceKey == prepared.IssuanceKey);
        Assert.Contains(history, row => row.IssuanceKey == secondPrepared.IssuanceKey);
    }

    [Fact]
    public async Task PrepareWithoutPreviewTokenFailsRequiredAndDoesNotPersist()
    {
        HttpClient http = factory.CreateClient();
        string sessionToken = await LoginAsync(http);
        StudentProfileFullHttpClient client = new(http);
        StudentProfileFullCallScope scope =
            new(sessionToken, CycleCodes.Collegial, factory.CurrentSchoolYear, AppVersion);
        StudentProfileFullResponse response = await client.GetProfileAsync(
            Pencil2ServerTestFactory.CollegialStudent1Code, factory.CurrentSchoolYear, null, scope);

        CalculationIssuanceRecord missingTokenRecord = BuildRecord(response, NewKey());
        Pencil2ApiException missing = await Assert.ThrowsAsync<Pencil2ApiException>(
            () => client.PrepareIssuanceAsync(
                new StudentProfilePrepareIssuanceRequest(missingTokenRecord, string.Empty),
                scope,
                NewOperationId()));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, missing.StatusCode);
        Assert.Equal("CALCULATION_PREVIEW_REQUIRED", missing.ErrorCode);
        Assert.False(await IssuanceExistsAsync(missingTokenRecord.IssuanceKey));

        // The preserved legacy overload must surface the same precise,
        // recoverable error instead of an opaque binding failure.
        CalculationIssuanceRecord legacyRecord = BuildRecord(response, NewKey());
        Pencil2ApiException legacy = await Assert.ThrowsAsync<Pencil2ApiException>(
            () => client.PrepareIssuanceAsync(legacyRecord, scope, NewOperationId()));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, legacy.StatusCode);
        Assert.Equal("CALCULATION_PREVIEW_REQUIRED", legacy.ErrorCode);
        Assert.False(await IssuanceExistsAsync(legacyRecord.IssuanceKey));
    }

    [Fact]
    public async Task PrepareWithTamperedSnapshotOrForeignTokenFailsMismatchAndDoesNotPersist()
    {
        HttpClient http = factory.CreateClient();
        string sessionToken = await LoginAsync(http);
        StudentProfileFullHttpClient client = new(http);
        StudentProfileFullCallScope scope =
            new(sessionToken, CycleCodes.Collegial, factory.CurrentSchoolYear, AppVersion);
        StudentProfileFullResponse response = await client.GetProfileAsync(
            Pencil2ServerTestFactory.CollegialStudent1Code, factory.CurrentSchoolYear, null, scope);

        // Tamper the frozen averages consistently (snapshot, headers and hash
        // all agree with each other, but not with the authenticated preview).
        AcademicGradingSnapshot canonical = AcademicGradingSnapshot.FromProfile(
            response.Profile, response.SchoolYear, response.CycleCode, blank: false);
        AcademicGradingSnapshot tampered = canonical with { GeneralAverage = 19.75 };
        CalculationIssuanceRecord tamperedRecord = BuildRecord(response, NewKey(), tampered);
        Pencil2ApiException tamperedError = await Assert.ThrowsAsync<Pencil2ApiException>(
            () => client.PrepareIssuanceAsync(
                new StudentProfilePrepareIssuanceRequest(tamperedRecord, response.PreviewToken!),
                scope,
                NewOperationId()));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, tamperedError.StatusCode);
        Assert.Equal("CALCULATION_PREVIEW_MISMATCH", tamperedError.ErrorCode);
        Assert.False(await IssuanceExistsAsync(tamperedRecord.IssuanceKey));

        // A preview token issued for another student record must not authorize
        // this student's frozen record.
        StudentProfileFullResponse otherResponse = await client.GetProfileAsync(
            Pencil2ServerTestFactory.CollegialStudent2Code, factory.CurrentSchoolYear, null, scope);
        CalculationIssuanceRecord foreignRecord = BuildRecord(response, NewKey());
        Pencil2ApiException foreignError = await Assert.ThrowsAsync<Pencil2ApiException>(
            () => client.PrepareIssuanceAsync(
                new StudentProfilePrepareIssuanceRequest(foreignRecord, otherResponse.PreviewToken!),
                scope,
                NewOperationId()));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, foreignError.StatusCode);
        Assert.Equal("CALCULATION_PREVIEW_MISMATCH", foreignError.ErrorCode);
        Assert.False(await IssuanceExistsAsync(foreignRecord.IssuanceKey));
    }

    private CalculationIssuanceRecord BuildRecord(
        StudentProfileFullResponse response,
        string issuanceKey,
        AcademicGradingSnapshot? snapshotOverride = null) =>
        BuildRecord(factory.PrincipalUserId, response, issuanceKey, snapshotOverride);

    internal static CalculationIssuanceRecord BuildRecord(
        long principalUserId,
        StudentProfileFullResponse response,
        string issuanceKey,
        AcademicGradingSnapshot? snapshotOverride = null)
    {
        AcademicGradingSnapshot snapshot = snapshotOverride ?? AcademicGradingSnapshot.FromProfile(
            response.Profile, response.SchoolYear, response.CycleCode, blank: false);
        (string json, string hash) = AcademicGradingSnapshot.SerializeAndHash(snapshot);
        return new CalculationIssuanceRecord
        {
            IssuanceKey = issuanceKey,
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
                ? DateOnly.ParseExact(referenceDate, "yyyy-MM-dd", CultureInfo.InvariantCulture)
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
            ActorUserId = principalUserId.ToString(CultureInfo.InvariantCulture),
            ActorName = Pencil2ServerTestFactory.PrincipalUserName,
            PreparedAt = DateTime.UtcNow,
        };
    }

    private async Task<bool> IssuanceExistsAsync(string issuanceKey)
    {
        await using Pencil2DbContext db = factory.CreateDbContext();
        return await db.CalculationIssuances.AsNoTracking()
            .AnyAsync(row => row.IssuanceKey == issuanceKey);
    }

    private static string NewKey() => $"ISS-PREV-{Guid.NewGuid():N}";

    private static string NewOperationId() => Guid.NewGuid().ToString("N");

    private static async Task<string> LoginAsync(
        HttpClient http,
        string userName = Pencil2ServerTestFactory.PrincipalUserName)
    {
        Pencil2HttpPilotClient loginClient = new(http);
        LoginResponse login = await loginClient.LoginAsync(
            new LoginRequest(userName, Pencil2ServerTestFactory.TestPassword));
        return login.SessionToken;
    }
}
