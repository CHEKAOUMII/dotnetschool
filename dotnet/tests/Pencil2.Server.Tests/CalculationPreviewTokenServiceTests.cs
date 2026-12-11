using Microsoft.Extensions.Options;
using Pencil2.Application.Issuance;
using Pencil2.Domain.Common;
using Pencil2.Domain.Issuance;
using Pencil2.Server.Security;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class CalculationPreviewTokenServiceTests
{
    private static readonly DateTimeOffset IssuedAt = new(2026, 12, 9, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void IssueExpiresFifteenMinutesAfterIssuanceWhenSessionOutlastsPreview()
    {
        MutableClock clock = new(IssuedAt);
        CalculationPreviewTokenService service = CreateService(clock);
        AcademicGradingSnapshot snapshot = CreateSnapshot();

        (_, DateTimeOffset expiresAtUtc) = service.Issue(
            CreateContext(absoluteExpiresAtUtc: IssuedAt.AddHours(12)), snapshot, snapshot.StudentCode);

        Assert.Equal(IssuedAt.AddMinutes(15), expiresAtUtc);
    }

    [Fact]
    public void IssueExpiresAtIssuingSessionEndWhenSessionEndsBeforeFifteenMinutes()
    {
        MutableClock clock = new(IssuedAt);
        CalculationPreviewTokenService service = CreateService(clock);
        AcademicGradingSnapshot snapshot = CreateSnapshot();
        DateTimeOffset sessionEnd = IssuedAt.AddMinutes(5);

        (_, DateTimeOffset expiresAtUtc) = service.Issue(
            CreateContext(absoluteExpiresAtUtc: sessionEnd), snapshot, snapshot.StudentCode);

        Assert.Equal(sessionEnd, expiresAtUtc);
    }

    [Fact]
    public void ValidateMatchingFrozenRecordSucceedsUntilExpiry()
    {
        MutableClock clock = new(IssuedAt);
        CalculationPreviewTokenService service = CreateService(clock);
        ServerRequestContext context = CreateContext(absoluteExpiresAtUtc: IssuedAt.AddHours(12));
        AcademicGradingSnapshot snapshot = CreateSnapshot();
        (string token, _) = service.Issue(context, snapshot, snapshot.StudentCode);
        CalculationIssuanceRecord record = CreateRecord(snapshot);

        service.Validate(token, context, record);

        clock.Advance(TimeSpan.FromMinutes(14).Add(TimeSpan.FromSeconds(59)));
        service.Validate(token, context, record);
    }

    [Fact]
    public void ValidateExpiredTokenThrowsPreviewExpired()
    {
        MutableClock clock = new(IssuedAt);
        CalculationPreviewTokenService service = CreateService(clock);
        ServerRequestContext context = CreateContext(absoluteExpiresAtUtc: IssuedAt.AddHours(12));
        AcademicGradingSnapshot snapshot = CreateSnapshot();
        (string token, _) = service.Issue(context, snapshot, snapshot.StudentCode);

        clock.Advance(TimeSpan.FromMinutes(15));

        BusinessRuleException ex = Assert.Throws<BusinessRuleException>(
            () => service.Validate(token, context, CreateRecord(snapshot)));
        Assert.Equal(CalculationPreviewTokenService.PreviewExpiredCode, ex.Code);
        Assert.Equal("CALCULATION_PREVIEW_EXPIRED", ex.Code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ValidateMissingTokenThrowsPreviewRequired(string? token)
    {
        MutableClock clock = new(IssuedAt);
        CalculationPreviewTokenService service = CreateService(clock);

        BusinessRuleException ex = Assert.Throws<BusinessRuleException>(
            () => service.Validate(token, CreateContext(IssuedAt.AddHours(12)), CreateRecord(CreateSnapshot())));
        Assert.Equal("CALCULATION_PREVIEW_REQUIRED", ex.Code);
    }

    [Fact]
    public void ValidateTamperedSnapshotThrowsPreviewMismatch()
    {
        MutableClock clock = new(IssuedAt);
        CalculationPreviewTokenService service = CreateService(clock);
        ServerRequestContext context = CreateContext(absoluteExpiresAtUtc: IssuedAt.AddHours(12));
        AcademicGradingSnapshot snapshot = CreateSnapshot();
        (string token, _) = service.Issue(context, snapshot, snapshot.StudentCode);

        AcademicGradingSnapshot tampered = snapshot with { GeneralAverage = 19.5 };

        BusinessRuleException ex = Assert.Throws<BusinessRuleException>(
            () => service.Validate(token, context, CreateRecord(tampered)));
        Assert.Equal("CALCULATION_PREVIEW_MISMATCH", ex.Code);
    }

    [Fact]
    public void ValidateTokenForOtherSessionThrowsPreviewMismatch()
    {
        MutableClock clock = new(IssuedAt);
        CalculationPreviewTokenService service = CreateService(clock);
        AcademicGradingSnapshot snapshot = CreateSnapshot();
        (string token, _) = service.Issue(
            CreateContext(absoluteExpiresAtUtc: IssuedAt.AddHours(12)), snapshot, snapshot.StudentCode);

        BusinessRuleException ex = Assert.Throws<BusinessRuleException>(
            () => service.Validate(
                token,
                CreateContext(absoluteExpiresAtUtc: IssuedAt.AddHours(12), tokenHash: "OTHER-SESSION-HASH", userId: 99),
                CreateRecord(snapshot)));
        Assert.Equal("CALCULATION_PREVIEW_MISMATCH", ex.Code);
    }

    [Fact]
    public void ValidateTokenSignedWithDifferentKeyThrowsPreviewMismatch()
    {
        MutableClock clock = new(IssuedAt);
        AcademicGradingSnapshot snapshot = CreateSnapshot();
        ServerRequestContext context = CreateContext(absoluteExpiresAtUtc: IssuedAt.AddHours(12));
        CalculationPreviewTokenService otherKey = CreateService(clock, "a-different-signing-key-for-tests");
        (string foreignToken, _) = otherKey.Issue(context, snapshot, snapshot.StudentCode);

        CalculationPreviewTokenService service = CreateService(clock);

        BusinessRuleException ex = Assert.Throws<BusinessRuleException>(
            () => service.Validate(foreignToken, context, CreateRecord(snapshot)));
        Assert.Equal("CALCULATION_PREVIEW_MISMATCH", ex.Code);
    }

    [Fact]
    public void ValidateMalformedTokenThrowsPreviewMismatch()
    {
        MutableClock clock = new(IssuedAt);
        CalculationPreviewTokenService service = CreateService(clock);

        BusinessRuleException ex = Assert.Throws<BusinessRuleException>(
            () => service.Validate(
                "not-a-preview-token",
                CreateContext(IssuedAt.AddHours(12)),
                CreateRecord(CreateSnapshot())));
        Assert.Equal("CALCULATION_PREVIEW_MISMATCH", ex.Code);
    }

    private static CalculationPreviewTokenService CreateService(MutableClock clock, string key = "unit-test-signing-key")
    {
        ServerOptions options = new() { CorrectionSigningKey = key };
        return new CalculationPreviewTokenService(clock, Options.Create(options));
    }

    private static ServerRequestContext CreateContext(
        DateTimeOffset absoluteExpiresAtUtc,
        string tokenHash = "SESSION-HASH",
        long userId = 7) =>
        new(
            new OpaqueSessionRecord(
                TokenHash: tokenHash,
                UserId: userId,
                UserName: "principal",
                Email: null,
                Role: "Principal",
                AllowedCycles: ["collegial"],
                LoginGeneration: 1,
                CreatedAtUtc: IssuedAt.AddHours(-1),
                AbsoluteExpiresAtUtc: absoluteExpiresAtUtc,
                SlidingExpiresAtUtc: IssuedAt.AddMinutes(30)),
            ActiveCycleCode: "collegial",
            SelectedSchoolYear: "2026/2027",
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
            ActorName = "principal",
            PreparedAt = IssuedAt.UtcDateTime,
        };
    }

    private sealed class MutableClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; private set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;

        public void Advance(TimeSpan delta) => Now += delta;
    }
}
