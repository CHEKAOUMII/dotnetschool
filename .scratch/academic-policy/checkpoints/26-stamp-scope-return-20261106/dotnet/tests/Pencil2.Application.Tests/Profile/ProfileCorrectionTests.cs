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

    private sealed class FixedClock : TimeProvider
    {
        private readonly DateTimeOffset _now;

        public FixedClock(DateTimeOffset now)
        {
            _now = now;
        }

        public override DateTimeOffset GetUtcNow() => _now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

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
        var baseRow = new StudentProfileData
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

        string baseHash = ProfileCorrection.Fingerprint(baseRow);
        Assert.False(string.IsNullOrWhiteSpace(baseHash));

        // Test every scalar mutation produces a different hash
        var mutatedId = CloneWith(baseRow, r => r.Id = 11);
        Assert.NotEqual(baseHash, ProfileCorrection.Fingerprint(mutatedId));

        var mutatedStudentId = CloneWith(baseRow, r => r.StudentId = 43);
        Assert.NotEqual(baseHash, ProfileCorrection.Fingerprint(mutatedStudentId));

        var mutatedStudentCode = CloneWith(baseRow, r => r.StudentCode = "C999");
        Assert.NotEqual(baseHash, ProfileCorrection.Fingerprint(mutatedStudentCode));

        var mutatedYear = CloneWith(baseRow, r => r.SchoolYear = "2024/2025");
        Assert.NotEqual(baseHash, ProfileCorrection.Fingerprint(mutatedYear));

        var mutatedCycle = CloneWith(baseRow, r => r.CycleCode = "college");
        Assert.NotEqual(baseHash, ProfileCorrection.Fingerprint(mutatedCycle));

        var mutatedTab = CloneWith(baseRow, r => r.TabKey = "health");
        Assert.NotEqual(baseHash, ProfileCorrection.Fingerprint(mutatedTab));

        var mutatedJson = CloneWith(baseRow, r => r.DataJson = "{\"family_size\":5}");
        Assert.NotEqual(baseHash, ProfileCorrection.Fingerprint(mutatedJson));

        var mutatedUpdatedBy = CloneWith(baseRow, r => r.UpdatedBy = "actor2");
        Assert.NotEqual(baseHash, ProfileCorrection.Fingerprint(mutatedUpdatedBy));

        var mutatedCreatedAt = CloneWith(baseRow, r => r.CreatedAt = new DateTime(2025, 9, 2, 8, 0, 0, DateTimeKind.Utc));
        Assert.NotEqual(baseHash, ProfileCorrection.Fingerprint(mutatedCreatedAt));

        var mutatedUpdatedAt = CloneWith(baseRow, r => r.UpdatedAt = new DateTime(2025, 10, 2, 8, 0, 0, DateTimeKind.Utc));
        Assert.NotEqual(baseHash, ProfileCorrection.Fingerprint(mutatedUpdatedAt));

        var mutatedDeletedAt = CloneWith(baseRow, r => r.DeletedAt = new DateTime(2025, 11, 1, 8, 0, 0, DateTimeKind.Utc));
        Assert.NotEqual(baseHash, ProfileCorrection.Fingerprint(mutatedDeletedAt));

        // Absent fingerprint is distinct
        string absentHash = ProfileCorrection.FingerprintAbsent(42, "C123456", Year, Cycle, "economic");
        Assert.NotEqual(baseHash, absentHash);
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

    [Fact]
    public void ValidateWithClockRefusesCurrentAndFutureYears()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 11, 5, 12, 0, 0, TimeSpan.Zero));
        ProfileTabSanitizer.Sanitize("economic", "{\"eco_status\":\"modest\"}", out string sanitized);

        // Historical year 2025/2026 succeeds
        var historicalRequest = new ProfileCorrectionRequest(
            1, "C123", "2025/2026", Cycle, "economic", null, "HASH", sanitized, "Reason");
        ProfileCorrection.Validate(historicalRequest, clock);

        // Current year 2026/2027 refuses
        var currentYearRequest = historicalRequest with { SchoolYear = "2026/2027" };
        BusinessRuleException currentEx = Assert.Throws<BusinessRuleException>(
            () => ProfileCorrection.Validate(currentYearRequest, clock));
        Assert.Equal(AcademicWriteGuardErrorCodes.NonCurrentYear, currentEx.Code);

        // Future year 2027/2028 refuses
        var futureYearRequest = historicalRequest with { SchoolYear = "2027/2028" };
        BusinessRuleException futureEx = Assert.Throws<BusinessRuleException>(
            () => ProfileCorrection.Validate(futureYearRequest, clock));
        Assert.Equal(AcademicWriteGuardErrorCodes.NonCurrentYear, futureEx.Code);

        // Malformed year refuses
        var malformedRequest = historicalRequest with { SchoolYear = "2025-2026" };
        Assert.Throws<ArgumentException>(() => ProfileCorrection.Validate(malformedRequest, clock));
    }

    [Fact]
    public void TabAndFieldLabelsMapToExpectedArabicStrings()
    {
        Assert.Equal("الجانب الاقتصادي", ProfileCorrection.GetTabLabel("economic"));
        Assert.Equal("الجانب الاجتماعي", ProfileCorrection.GetTabLabel("social"));
        Assert.Equal("الجانب الصحي والنفسي", ProfileCorrection.GetTabLabel("health"));
        Assert.Equal("المواظبة والتتبع الفردي", ProfileCorrection.GetTabLabel("followup"));
        Assert.Equal("التوجيه الدراسي والمهني", ProfileCorrection.GetTabLabel("guidance"));

        Assert.Equal("الوضع الاقتصادي العام", ProfileCorrection.GetFieldLabel("economic", "eco_status"));
        Assert.Equal("مصدر الدخل الأساسي", ProfileCorrection.GetFieldLabel("economic", "income_source"));
        Assert.Equal("الحالة العائلية العامة", ProfileCorrection.GetFieldLabel("social", "family_status"));
        Assert.Equal("الحالة الصحية العامة", ProfileCorrection.GetFieldLabel("health", "health_gen"));
    }

    private static StudentProfileData CloneWith(StudentProfileData original, Action<StudentProfileData> modify)
    {
        var clone = new StudentProfileData
        {
            Id = original.Id,
            StudentId = original.StudentId,
            StudentCode = original.StudentCode,
            SchoolYear = original.SchoolYear,
            CycleCode = original.CycleCode,
            TabKey = original.TabKey,
            DataJson = original.DataJson,
            UpdatedBy = original.UpdatedBy,
            CreatedAt = original.CreatedAt,
            UpdatedAt = original.UpdatedAt,
            DeletedAt = original.DeletedAt,
        };
        modify(clone);
        return clone;
    }
}
