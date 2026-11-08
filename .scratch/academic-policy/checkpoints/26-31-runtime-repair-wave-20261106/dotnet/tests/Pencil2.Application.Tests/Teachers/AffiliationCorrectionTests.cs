using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Pencil2.Application.Auth;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Common;
using Pencil2.Domain.Teachers;
using Xunit;

namespace Pencil2.Application.Tests.Teachers;

public sealed class AffiliationCorrectionTests
{
    private const string Year = "2025/2026";
    private const string Cycle = "collegial";

    [Fact]
    public void ForBuildsExpectedOperationAndInputDigest()
    {
        var request = new AffiliationCorrectionRequest(
            TeacherId: 10,
            SchoolYear: Year,
            CycleCode: Cycle,
            ExpectedStateHash: "EXPECTED_HASH_123",
            ShouldExist: true,
            Note: "Administrative transfer note",
            IsActive: true,
            Reason: "Correction requested by administration",
            ExpectedRowId: 42);

        CorrectionOperation operation = AffiliationCorrection.For(request, Cycle);

        Assert.Equal("teacher_affiliation.manual", operation.Name);
        Assert.Equal(Year, operation.SchoolYear);
        Assert.Equal(Cycle, operation.CycleCode);
        Assert.Equal(Capability.TeachersWrite, operation.Capability);
        Assert.Equal("TeacherCycleAffiliation", operation.Target.EntityType);
        Assert.Equal("10:collegial", operation.Target.EntityId);

        Assert.False(string.IsNullOrWhiteSpace(operation.Target.InputDigest));

        // Semantically prove required binding of all identity and state fields
        Assert.NotEqual(operation.Target.InputDigest, AffiliationCorrection.For(request with { TeacherId = 99 }, Cycle).Target.InputDigest);
        Assert.NotEqual(operation.Target.InputDigest, AffiliationCorrection.For(request with { CycleCode = "qualifiant" }, Cycle).Target.InputDigest);
        Assert.NotEqual(operation.Target.InputDigest, AffiliationCorrection.For(request with { ExpectedStateHash = "OTHER_HASH" }, Cycle).Target.InputDigest);
        Assert.NotEqual(operation.Target.InputDigest, AffiliationCorrection.For(request with { ShouldExist = !request.ShouldExist }, Cycle).Target.InputDigest);
        Assert.NotEqual(operation.Target.InputDigest, AffiliationCorrection.For(request with { IsActive = !request.IsActive }, Cycle).Target.InputDigest);
        Assert.NotEqual(operation.Target.InputDigest, AffiliationCorrection.For(request with { Note = "Different Note" }, Cycle).Target.InputDigest);
        Assert.NotEqual(operation.Target.InputDigest, AffiliationCorrection.For(request with { ExpectedRowId = 999 }, Cycle).Target.InputDigest);

        // Pre-dialog staging freezes with empty/temporary reason; reason MUST be excluded from InputDigest
        var requestWithDifferentReason = request with { Reason = "Completely different reason entered in dialog" };
        Assert.Equal(operation.Target.InputDigest, AffiliationCorrection.For(requestWithDifferentReason, Cycle).Target.InputDigest);
    }

    [Fact]
    public void FingerprintIncludesMappedIdAndFullStateIdentity()
    {
        var aff1 = new TeacherCycleAffiliation
        {
            Id = 100,
            TeacherId = 15,
            SchoolYear = Year,
            CycleCode = Cycle,
            Source = AffiliationSource.Manual,
            IsActive = true,
            Reason = "Initial reason",
            Note = "Some note",
        };

        var aff2 = new TeacherCycleAffiliation
        {
            Id = 101, // Reinserted row with new surrogate Id
            TeacherId = 15,
            SchoolYear = Year,
            CycleCode = Cycle,
            Source = AffiliationSource.Manual,
            IsActive = true,
            Reason = "Initial reason",
            Note = "Some note",
        };

        // Surrogate Id is mapped on TeacherCycleAffiliation; changing Id alters fingerprint
        Assert.NotEqual(AffiliationCorrection.Fingerprint(aff1), AffiliationCorrection.Fingerprint(aff2));

        var affIdentical = new TeacherCycleAffiliation
        {
            Id = 100,
            TeacherId = 15,
            SchoolYear = Year,
            CycleCode = Cycle,
            Source = AffiliationSource.Manual,
            IsActive = true,
            Reason = "Initial reason",
            Note = "Some note",
        };
        Assert.Equal(AffiliationCorrection.Fingerprint(aff1), AffiliationCorrection.Fingerprint(affIdentical));

        // Scalar changes must alter fingerprint
        var affModified = new TeacherCycleAffiliation
        {
            Id = 100,
            TeacherId = 15,
            SchoolYear = Year,
            CycleCode = Cycle,
            Source = AffiliationSource.Manual,
            IsActive = false,
            Reason = "Initial reason",
            Note = "Some note",
        };
        Assert.NotEqual(AffiliationCorrection.Fingerprint(aff1), AffiliationCorrection.Fingerprint(affModified));
    }

    [Fact]
    public void FingerprintAbsentReturnsExpectedRepresentation()
    {
        string hash = AffiliationCorrection.FingerprintAbsent(20, Year, Cycle);
        Assert.False(string.IsNullOrWhiteSpace(hash));
        Assert.Equal(64, hash.Length);

        // Different teacherId, year, or cycle changes the absent fingerprint
        Assert.NotEqual(hash, AffiliationCorrection.FingerprintAbsent(21, Year, Cycle));
        Assert.NotEqual(hash, AffiliationCorrection.FingerprintAbsent(20, "2024/2025", Cycle));
        Assert.NotEqual(hash, AffiliationCorrection.FingerprintAbsent(20, Year, "qualifiant"));

        byte[] expectedBytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            present = false,
            TeacherId = 20,
            SchoolYear = Year,
            CycleCode = Cycle,
        });
        string expectedHash = Convert.ToHexString(SHA256.HashData(expectedBytes));
        Assert.Equal(expectedHash, hash);
    }

    [Theory]
    [InlineData(0, Year, Cycle, "HASH", "Reason", true)]
    [InlineData(1, "invalid_year", Cycle, "HASH", "Reason", true)]
    [InlineData(1, Year, "", "HASH", "Reason", true)]
    [InlineData(1, Year, Cycle, "", "Reason", true)]
    public void ValidateRejectsInvalidInputs(
        int teacherId, string year, string cycle, string hash, string reason, bool shouldExist)
    {
        var request = new AffiliationCorrectionRequest(
            teacherId, year, cycle, hash, shouldExist, null, true, reason);

        Assert.ThrowsAny<Exception>(() => AffiliationCorrection.Validate(request));
    }

    [Fact]
    public void ValidateAllowsBlankReasonForPreDialogStaging()
    {
        var stagingRequest = new AffiliationCorrectionRequest(
            1, Year, Cycle, "HASH", true, null, true, string.Empty);

        // Blank reason MUST remain preparable during pre-dialog freezing;
        // confirmation/publication gates enforce non-blank reason.
        AffiliationCorrection.Validate(stagingRequest);
    }
}
