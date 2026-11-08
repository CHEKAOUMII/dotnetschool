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
    public void For_BuildsExpectedOperationAndInputDigest()
    {
        var request = new AffiliationCorrectionRequest(
            TeacherId: 10,
            SchoolYear: Year,
            CycleCode: Cycle,
            ExpectedStateHash: "EXPECTED_HASH_123",
            ShouldExist: true,
            Note: "Administrative transfer note",
            IsActive: true,
            Reason: "Correction requested by administration");

        CorrectionOperation operation = AffiliationCorrection.For(request, Cycle);

        Assert.Equal("teacher_affiliation.manual", operation.Name);
        Assert.Equal(Year, operation.SchoolYear);
        Assert.Equal(Cycle, operation.CycleCode);
        Assert.Equal(Capability.TeachersWrite, operation.Capability);
        Assert.Equal("TeacherCycleAffiliation", operation.Target.EntityType);
        Assert.Equal("10:collegial", operation.Target.EntityId);

        string expectedNoteHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(request.Note!)));
        byte[] expectedDigestBytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            request.TeacherId,
            request.SchoolYear,
            request.CycleCode,
            request.ExpectedStateHash,
            request.ShouldExist,
            request.IsActive,
            NoteHash = expectedNoteHash,
        });
        string expectedDigest = Convert.ToHexString(SHA256.HashData(expectedDigestBytes));
        Assert.Equal(expectedDigest, operation.Target.InputDigest);
    }

    [Fact]
    public void Fingerprint_OmitsSurrogateId_AndBindsAllMappedScalars()
    {
        var aff1 = new TeacherCycleAffiliation
        {
            Id = 0, // Pre-generated / unsaved Id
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
            Id = 999, // Persisted row with assigned surrogate Id
            TeacherId = 15,
            SchoolYear = Year,
            CycleCode = Cycle,
            Source = AffiliationSource.Manual,
            IsActive = true,
            Reason = "Initial reason",
            Note = "Some note",
        };

        // Surrogate Id must NOT affect fingerprint
        Assert.Equal(AffiliationCorrection.Fingerprint(aff1), AffiliationCorrection.Fingerprint(aff2));

        // Scalar changes must alter fingerprint
        var affModified = new TeacherCycleAffiliation
        {
            Id = 999,
            TeacherId = 15,
            SchoolYear = Year,
            CycleCode = Cycle,
            Source = AffiliationSource.Manual,
            IsActive = false,
            Reason = "Initial reason",
            Note = "Some note",
        };
        Assert.NotEqual(AffiliationCorrection.Fingerprint(aff2), AffiliationCorrection.Fingerprint(affModified));
    }

    [Fact]
    public void FingerprintAbsent_ReturnsExpectedRepresentation()
    {
        string hash = AffiliationCorrection.FingerprintAbsent(20, Year, Cycle);
        string expectedRaw = $"ABSENT:20:{Cycle}:{Year}";
        string expectedHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(expectedRaw)));
        Assert.Equal(expectedHash, hash);
    }

    [Theory]
    [InlineData(0, Year, Cycle, "HASH", "Reason", true)]
    [InlineData(1, "invalid_year", Cycle, "HASH", "Reason", true)]
    [InlineData(1, Year, "", "HASH", "Reason", true)]
    [InlineData(1, Year, Cycle, "", "Reason", true)]
    [InlineData(1, Year, Cycle, "HASH", "", true)]
    public void Validate_RejectsInvalidInputs(
        int teacherId, string year, string cycle, string hash, string reason, bool shouldExist)
    {
        var request = new AffiliationCorrectionRequest(
            teacherId, year, cycle, hash, shouldExist, null, true, reason);

        Assert.ThrowsAny<Exception>(() => AffiliationCorrection.Validate(request));
    }
}
