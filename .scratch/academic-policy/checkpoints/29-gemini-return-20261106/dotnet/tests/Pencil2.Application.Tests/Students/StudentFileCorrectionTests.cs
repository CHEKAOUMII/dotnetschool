using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Pencil2.Application.Auth;
using Pencil2.Application.Students;
using Pencil2.Domain.Common;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.Application.Tests.Students;

public sealed class StudentFileCorrectionTests
{
    private const string Year = "2025/2026";
    private const string Cycle = "qualifiant";

    [Fact]
    public void ForBuildsExpectedOperationAndInputDigest()
    {
        var request = new StudentFileCorrectionRequest(
            StudentId: 42,
            StudentCode: "C123456",
            SchoolYear: Year,
            CycleCode: Cycle,
            DocKey: "bac_cert",
            ProposedIsPresent: true,
            ExpectedUpdatedAt: new DateTime(2025, 10, 1, 12, 0, 0, DateTimeKind.Utc),
            ExpectedStateHash: "EXPECTED_STATE_HASH_ABC",
            Reason: "Official review of file documents");

        CorrectionOperation operation = StudentFileCorrection.For(request, Cycle);

        Assert.Equal("student_file.update", operation.Name);
        Assert.Equal(Year, operation.SchoolYear);
        Assert.Equal(Cycle, operation.CycleCode);
        Assert.Equal(Capability.StudentFilesWrite, operation.Capability);
        Assert.Equal(nameof(StudentFile), operation.Target.EntityType);
        Assert.Equal("42:bac_cert", operation.Target.EntityId);

        Assert.NotNull(operation.Target.InputDigest);
        Assert.False(string.IsNullOrWhiteSpace(operation.Target.InputDigest));

        byte[] expectedDigestBytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            request.StudentCode,
            request.SchoolYear,
            request.CycleCode,
            DocKey = "bac_cert",
            request.StudentId,
            request.ProposedIsPresent,
            request.ExpectedStateHash,
            request.ExpectedUpdatedAt,
        });
        string expectedDigest = Convert.ToHexString(SHA256.HashData(expectedDigestBytes));
        Assert.Equal(expectedDigest, operation.Target.InputDigest);
    }

    [Fact]
    public void FingerprintCoversAllNineMappedScalars()
    {
        var baseRow = new StudentFile
        {
            Id = 10,
            StudentId = 42,
            DocKey = "identity_photo",
            IsPresent = false,
            SchoolYear = Year,
            CycleCode = Cycle,
            CreatedAt = new DateTime(2025, 9, 1, 8, 0, 0, DateTimeKind.Utc),
            UpdatedAt = new DateTime(2025, 10, 1, 8, 0, 0, DateTimeKind.Utc),
            DeletedAt = null,
        };

        string baseHash = StudentFileCorrection.Fingerprint(baseRow);
        Assert.NotNull(baseHash);

        // 1. Id change
        var diffId = new StudentFile
        {
            Id = 11, StudentId = 42, DocKey = "identity_photo", IsPresent = false,
            SchoolYear = Year, CycleCode = Cycle, CreatedAt = baseRow.CreatedAt, UpdatedAt = baseRow.UpdatedAt, DeletedAt = null,
        };
        Assert.NotEqual(baseHash, StudentFileCorrection.Fingerprint(diffId));

        // 2. StudentId change
        var diffStudentId = new StudentFile
        {
            Id = 10, StudentId = 43, DocKey = "identity_photo", IsPresent = false,
            SchoolYear = Year, CycleCode = Cycle, CreatedAt = baseRow.CreatedAt, UpdatedAt = baseRow.UpdatedAt, DeletedAt = null,
        };
        Assert.NotEqual(baseHash, StudentFileCorrection.Fingerprint(diffStudentId));

        // 3. DocKey change
        var diffDocKey = new StudentFile
        {
            Id = 10, StudentId = 42, DocKey = "birth_certificate", IsPresent = false,
            SchoolYear = Year, CycleCode = Cycle, CreatedAt = baseRow.CreatedAt, UpdatedAt = baseRow.UpdatedAt, DeletedAt = null,
        };
        Assert.NotEqual(baseHash, StudentFileCorrection.Fingerprint(diffDocKey));

        // 4. IsPresent change
        var diffPresent = new StudentFile
        {
            Id = 10, StudentId = 42, DocKey = "identity_photo", IsPresent = true,
            SchoolYear = Year, CycleCode = Cycle, CreatedAt = baseRow.CreatedAt, UpdatedAt = baseRow.UpdatedAt, DeletedAt = null,
        };
        Assert.NotEqual(baseHash, StudentFileCorrection.Fingerprint(diffPresent));

        // 5. SchoolYear change
        var diffYear = new StudentFile
        {
            Id = 10, StudentId = 42, DocKey = "identity_photo", IsPresent = false,
            SchoolYear = "2024/2025", CycleCode = Cycle, CreatedAt = baseRow.CreatedAt, UpdatedAt = baseRow.UpdatedAt, DeletedAt = null,
        };
        Assert.NotEqual(baseHash, StudentFileCorrection.Fingerprint(diffYear));

        // 6. CycleCode change
        var diffCycle = new StudentFile
        {
            Id = 10, StudentId = 42, DocKey = "identity_photo", IsPresent = false,
            SchoolYear = Year, CycleCode = "collegial", CreatedAt = baseRow.CreatedAt, UpdatedAt = baseRow.UpdatedAt, DeletedAt = null,
        };
        Assert.NotEqual(baseHash, StudentFileCorrection.Fingerprint(diffCycle));

        // 7. CreatedAt change
        var diffCreated = new StudentFile
        {
            Id = 10, StudentId = 42, DocKey = "identity_photo", IsPresent = false,
            SchoolYear = Year, CycleCode = Cycle, CreatedAt = baseRow.CreatedAt.AddDays(1), UpdatedAt = baseRow.UpdatedAt, DeletedAt = null,
        };
        Assert.NotEqual(baseHash, StudentFileCorrection.Fingerprint(diffCreated));

        // 8. UpdatedAt change
        var diffUpdated = new StudentFile
        {
            Id = 10, StudentId = 42, DocKey = "identity_photo", IsPresent = false,
            SchoolYear = Year, CycleCode = Cycle, CreatedAt = baseRow.CreatedAt, UpdatedAt = baseRow.UpdatedAt.AddDays(1), DeletedAt = null,
        };
        Assert.NotEqual(baseHash, StudentFileCorrection.Fingerprint(diffUpdated));

        // 9. DeletedAt change
        var diffDeleted = new StudentFile
        {
            Id = 10, StudentId = 42, DocKey = "identity_photo", IsPresent = false,
            SchoolYear = Year, CycleCode = Cycle, CreatedAt = baseRow.CreatedAt, UpdatedAt = baseRow.UpdatedAt,
            DeletedAt = new DateTime(2025, 11, 1, 0, 0, 0, DateTimeKind.Utc),
        };
        Assert.NotEqual(baseHash, StudentFileCorrection.Fingerprint(diffDeleted));
    }

    [Fact]
    public void FingerprintAbsentGeneratesConsistentStateHash()
    {
        string hash1 = StudentFileCorrection.FingerprintAbsent(42, Year, Cycle, "vaccination_record");
        string hash2 = StudentFileCorrection.FingerprintAbsent(42, Year, Cycle, "vaccination_record");
        Assert.Equal(hash1, hash2);

        string hashDifferentDoc = StudentFileCorrection.FingerprintAbsent(42, Year, Cycle, "other_doc");
        Assert.NotEqual(hash1, hashDifferentDoc);

        string hashDifferentStudent = StudentFileCorrection.FingerprintAbsent(99, Year, Cycle, "vaccination_record");
        Assert.NotEqual(hash1, hashDifferentStudent);
    }

    [Fact]
    public void ValidateEnforcesAllContractInvariants()
    {
        var valid = new StudentFileCorrectionRequest(
            StudentId: 42,
            StudentCode: "C123",
            SchoolYear: Year,
            CycleCode: Cycle,
            DocKey: "photo",
            ProposedIsPresent: true,
            ExpectedUpdatedAt: null,
            ExpectedStateHash: "HASH",
            Reason: "Reason");

        StudentFileCorrection.Validate(valid);

        // Positive student ID
        Assert.Throws<ArgumentException>(() => StudentFileCorrection.Validate(valid with { StudentId = 0 }));
        Assert.Throws<ArgumentException>(() => StudentFileCorrection.Validate(valid with { StudentId = -1 }));

        // Non-empty student code
        Assert.Throws<ArgumentException>(() => StudentFileCorrection.Validate(valid with { StudentCode = "" }));
        Assert.Throws<ArgumentException>(() => StudentFileCorrection.Validate(valid with { StudentCode = "   " }));

        // SchoolYear
        Assert.Throws<ArgumentException>(() => StudentFileCorrection.Validate(valid with { SchoolYear = "invalid" }));

        // CycleCode
        Assert.Throws<ArgumentException>(() => StudentFileCorrection.Validate(valid with { CycleCode = "" }));

        // DocKey non-blank and trimmed
        Assert.Throws<ArgumentException>(() => StudentFileCorrection.Validate(valid with { DocKey = "" }));
        Assert.Throws<ArgumentException>(() => StudentFileCorrection.Validate(valid with { DocKey = "  photo  " }));

        // ExpectedStateHash
        Assert.Throws<ArgumentException>(() => StudentFileCorrection.Validate(valid with { ExpectedStateHash = "" }));
    }
}
