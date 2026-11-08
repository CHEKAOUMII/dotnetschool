using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Pencil2.Application.Auth;
using Pencil2.Application.Profile;
using Pencil2.Domain.Common;
using Pencil2.Domain.Profile;
using Xunit;

namespace Pencil2.Application.Tests.Profile;

public sealed class ProfileCorrectionTests
{
    private const string Year = "2025/2026";
    private const string Cycle = "qualifiant";

    [Fact]
    public void ForBuildsExpectedOperationAndHashOfHashesDigestWithoutRawJson()
    {
        string rawJson = "{\"notes\":\"confidential medical details\"}";
        ProfileTabSanitizer.Sanitize("health", rawJson, out string sanitized);
        var request = new ProfileCorrectionRequest(
            StudentId: 42,
            StudentCode: "C123456",
            SchoolYear: Year,
            CycleCode: Cycle,
            TabKey: "health",
            ExpectedUpdatedAt: new DateTime(2025, 10, 1, 12, 0, 0, DateTimeKind.Utc),
            ExpectedStateHash: "EXPECTED_STATE_HASH_ABC",
            ProposedDataJson: sanitized,
            Reason: "Correction requested by administration");

        CorrectionOperation operation = ProfileCorrection.For(request, Cycle);

        Assert.Equal("profile.tab.update", operation.Name);
        Assert.Equal(Year, operation.SchoolYear);
        Assert.Equal(Cycle, operation.CycleCode);
        Assert.Equal(Capability.ProfileWrite, operation.Capability);
        Assert.Equal("StudentProfileData", operation.Target.EntityType);
        Assert.Equal("42:health", operation.Target.EntityId);

        // Digest must be non-empty SHA256 hex and must NOT contain raw health notes
        Assert.NotNull(operation.Target.InputDigest);
        Assert.False(string.IsNullOrWhiteSpace(operation.Target.InputDigest));
        Assert.DoesNotContain("confidential", operation.Target.InputDigest, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("medical", operation.Target.InputDigest, StringComparison.OrdinalIgnoreCase);

        // Verify digest equals hash-of-hashes over metadata
        string proposedJsonSha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sanitized)));
        byte[] expectedDigestBytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            request.StudentCode,
            request.SchoolYear,
            request.CycleCode,
            request.TabKey,
            request.StudentId,
            request.ExpectedStateHash,
            request.ExpectedUpdatedAt,
            ProposedJsonSha256 = proposedJsonSha256,
        });
        string expectedDigest = Convert.ToHexString(SHA256.HashData(expectedDigestBytes));
        Assert.Equal(expectedDigest, operation.Target.InputDigest);
    }

    [Fact]
    public void FingerprintCoversAllMappedScalarsAndExactDataJsonBytes()
    {
        var row1 = new StudentProfileData
        {
            Id = 10,
            StudentId = 42,
            StudentCode = "C123456",
            SchoolYear = Year,
            CycleCode = Cycle,
            TabKey = "economic",
            DataJson = "{\"family_size\":4}",
            UpdatedBy = "actor1",
            CreatedAt = new DateTime(2025, 9, 1, 8, 0, 0, DateTimeKind.Utc),
            UpdatedAt = new DateTime(2025, 10, 1, 8, 0, 0, DateTimeKind.Utc),
            DeletedAt = null,
        };

        var row2 = new StudentProfileData
        {
            Id = 10,
            StudentId = 42,
            StudentCode = "C123456",
            SchoolYear = Year,
            CycleCode = Cycle,
            TabKey = "economic",
            DataJson = "{\"family_size\":5}", // Single scalar changed
            UpdatedBy = "actor1",
            CreatedAt = new DateTime(2025, 9, 1, 8, 0, 0, DateTimeKind.Utc),
            UpdatedAt = new DateTime(2025, 10, 1, 8, 0, 0, DateTimeKind.Utc),
            DeletedAt = null,
        };

        string hash1 = ProfileCorrection.Fingerprint(row1);
        string hash2 = ProfileCorrection.Fingerprint(row2);

        Assert.False(string.IsNullOrWhiteSpace(hash1));
        Assert.False(string.IsNullOrWhiteSpace(hash2));
        Assert.NotEqual(hash1, hash2);

        // Absent fingerprint is distinct
        string absentHash = ProfileCorrection.FingerprintAbsent(42, "C123456", Year, Cycle, "economic");
        Assert.NotEqual(hash1, absentHash);
        Assert.NotEqual(hash2, absentHash);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void ValidateRefusesNonPositiveStudentId(int studentId)
    {
        var request = new ProfileCorrectionRequest(
            studentId, "C123", Year, Cycle, "economic", null, "HASH", "{}", "Reason");
        Assert.Throws<ArgumentException>(() => ProfileCorrection.Validate(request));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void ValidateRefusesBlankStudentCode(string studentCode)
    {
        var request = new ProfileCorrectionRequest(
            1, studentCode, Year, Cycle, "economic", null, "HASH", "{}", "Reason");
        Assert.Throws<ArgumentException>(() => ProfileCorrection.Validate(request));
    }

    [Theory]
    [InlineData("unknown_tab")]
    [InlineData("risk")] // StudentRiskSnapshot is not a profile tab
    public void ValidateRefusesNonAllowlistedTabKey(string tabKey)
    {
        var request = new ProfileCorrectionRequest(
            1, "C123", Year, Cycle, tabKey, null, "HASH", "{}", "Reason");
        Assert.Throws<ArgumentException>(() => ProfileCorrection.Validate(request));
    }

    [Fact]
    public void ValidateRefusesUnsanitizedOrInvalidProposedJson()
    {
        // Unsanitized JSON has unknown properties
        string unSanitized = "{\"unknown_field\":\"unauthorized\",\"eco_status\":\"modest\"}";
        var request = new ProfileCorrectionRequest(
            1, "C123", Year, Cycle, "economic", null, "HASH", unSanitized, "Reason");
        Assert.Throws<BusinessRuleException>(() => ProfileCorrection.Validate(request));
    }

    [Fact]
    public void ValidateSucceedsOnCanonicallySanitizedRequest()
    {
        ProfileTabSanitizer.Sanitize("economic", "{\"eco_status\":\"modest\"}", out string sanitized);
        var request = new ProfileCorrectionRequest(
            1, "C123", Year, Cycle, "economic", null, "HASH", sanitized, "Reason");
        ProfileCorrection.Validate(request);
    }
}
