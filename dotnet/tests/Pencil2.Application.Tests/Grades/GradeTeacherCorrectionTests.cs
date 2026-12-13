using System.Text.Json;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Grades;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.Application.Tests.Grades;

public sealed class GradeTeacherCorrectionTests
{
    private const string HistoricalYear = "2024/2025";
    private const string CurrentYear = "2026/2027";
    private const string Cycle = "qualifiant";

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 6, 1, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class TestSession(string role = Roles.Directeur, string cycle = Cycle) : ICorrectionSession
    {
        public ActorContext Current { get; set; } = new(10, cycle, new HashSet<string> { role });
        public CorrectionSessionStamp CorrectionStamp { get; set; } = new(1, 1, HistoricalYear);
    }

    private sealed class FakeTeacherCorrectionStore : IGradeTeacherCorrectionStore
    {
        public GradeTeacherCorrectionRequest? LastRequest { get; private set; }
        public Task<GradeTeacherCorrectionSnapshot?> ReadSnapshotAsync(int gradeId, CancellationToken ct = default) =>
            Task.FromResult<GradeTeacherCorrectionSnapshot?>(new GradeTeacherCorrectionSnapshot(
                gradeId, HistoricalYear, Cycle, "STU1", "Student One", "Math", "MATH", "EXAM_1", "1", "A",
                15.5, null, 1, "Old Teacher", "resolved",
                new DateTime(2024, 11, 1, 0, 0, 0, DateTimeKind.Utc), "HASH123"));

        public Task<IReadOnlyList<EligibleTeacherOption>> ListEligibleTeachersAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<EligibleTeacherOption>>(new List<EligibleTeacherOption>
            {
                new(2, "New Teacher", "Math", schoolYear, cycleCode, 100),
            });

        public Task CorrectAsync(GradeTeacherCorrectionRequest request, CancellationToken ct = default)
        {
            LastRequest = request;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeGradeStore : IGradeStore
    {
        public Task<GradePage> ListAsync(GradeFilter filter, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<GradeRecord>> ListByStudentAsync(string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<GradeRecord>> ListByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> CountAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => Task.FromResult(0);
        public Task<IReadOnlyList<GradeRecord>> ListZeroGradesAsync(GradeFilter filter, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<GradeRecord?> FindByIdAsync(int id, CancellationToken ct = default) => throw new NotImplementedException();
        public Task SaveAsync(GradeRecord record, string? actorUserId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task SaveManyAsync(IReadOnlyList<GradeRecord> records, string? actorUserId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<GradeWriteResult>> SaveManyWithResultsAsync(IReadOnlyList<GradeRecord> records, string? actorUserId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task DeleteAsync(int id, string? actorUserId, string? reason, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<GradeRecord>> ResolveTeacherAsync(ResolveGradeTeacherRequest request, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<GradeRecord>> PreviewReassignmentAsync(ReassignGradeTeacherRequest request, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ReassignGradeTeacherResult> ReassignTeacherAsync(ReassignGradeTeacherRequest request, CancellationToken ct = default) => throw new NotImplementedException();
    }

    private static GradeRecord CreateSampleGrade(int id = 1) => new()
    {
        Id = id,
        SchoolYear = HistoricalYear,
        CycleCode = Cycle,
        StudentId = 101,
        StudentCode = "STU1",
        Section = "A",
        Subject = "Math",
        Grade = 14.5,
        Semester = "1",
        SubjectCode = "MATH",
        Assessment = "EXAM_1",
        Absence = null,
        MassarStudentId = 9999,
        SourceFileName = "grades.xlsx",
        SourceSha256 = "sha256-abc",
        ImportBatchId = 5,
        TeacherId = 1,
        TeacherName = "Old Teacher",
        TeacherResolution = "unresolved",
        CreatedAt = new DateTime(2024, 10, 1, 10, 0, 0, DateTimeKind.Utc),
        UpdatedAt = new DateTime(2024, 10, 2, 10, 0, 0, DateTimeKind.Utc),
        DeletedAt = null,
        HasCellValue = true,
    };

    [Fact]
    public void OperationDigestBindsSectionExpectedTeacherAndUpdatedAt()
    {
        var reviewedTarget = new ReviewedTeacherTarget(2, "New Teacher", HistoricalYear, true, 10, Cycle, true);
        var request = new GradeTeacherCorrectionRequest(
            1, HistoricalYear, Cycle, "STU1", "Math", "MATH", "EXAM_1", "1", "A",
            1, "Old Teacher", "unresolved", new DateTime(2024, 10, 2, 10, 0, 0, DateTimeKind.Utc),
            2, "New Teacher", reviewedTarget, "Correction reason", "HASH123");

        string baseDigest = GradeTeacherCorrection.For(request, Cycle).Target.InputDigest!;
        Assert.False(string.IsNullOrWhiteSpace(baseDigest));

        // Section is part of the reviewed binding: a different section cannot reuse the digest.
        Assert.NotEqual(baseDigest,
            GradeTeacherCorrection.For(request with { Section = "B" }, Cycle).Target.InputDigest);

        // Expected old teacher identity is part of the binding.
        Assert.NotEqual(baseDigest,
            GradeTeacherCorrection.For(request with { ExpectedTeacherId = 9, ExpectedTeacherName = "Other" }, Cycle).Target.InputDigest);

        // Expected update timestamp is part of the binding.
        Assert.NotEqual(baseDigest,
            GradeTeacherCorrection.For(
                request with { ExpectedUpdatedAt = new DateTime(2024, 10, 3, 10, 0, 0, DateTimeKind.Utc) },
                Cycle).Target.InputDigest);

        // Cycle is part of the binding and must match the actor cycle at the guard.
        Assert.NotEqual(GradeTeacherCorrection.For(request, Cycle),
            GradeTeacherCorrection.For(request, "collegial"));
        Assert.Equal("A", GradeTeacherCorrection.For(request, Cycle).Target.RelatedSection);
    }

    [Fact]
    public void ValidationRequiresNonblankHashAndReasonSeparateFromDigest()
    {
        var validTarget = new ReviewedTeacherTarget(2, "New Teacher", HistoricalYear, true, 10, Cycle, true);
        var validRequest = new GradeTeacherCorrectionRequest(
            1, HistoricalYear, Cycle, "STU1", "Math", "MATH", "EXAM_1", "1", "A",
            1, "Old Teacher", "unresolved", DateTime.UtcNow, 2, "New Teacher", validTarget, "Reason", "HASH");

        Assert.Throws<ArgumentException>(() => GradeTeacherCorrection.Validate(
            validRequest with { ExpectedStateHash = "  " }));

        // Reason is deliberately excluded from the digest: two confirms of the same
        // reviewed intent share one digest, while each confirmation carries its reason.
        string digestA = GradeTeacherCorrection.For(validRequest with { Reason = "first reason" }, Cycle).Target.InputDigest!;
        string digestB = GradeTeacherCorrection.For(validRequest with { Reason = "second reason" }, Cycle).Target.InputDigest!;
        Assert.Equal(digestA, digestB);
    }

    [Fact]
    public void FingerprintSerializesAllMappedPropertiesAndIgnoresHasCellValue()
    {
        GradeRecord row1 = CreateSampleGrade(1);
        GradeRecord row2 = CreateSampleGrade(1);
        row2.HasCellValue = false; // NotMapped

        string hash1 = GradeTeacherCorrection.Fingerprint(row1);
        string hash2 = GradeTeacherCorrection.Fingerprint(row2);
        Assert.Equal(hash1, hash2);

        // Mutating any mapped property changes fingerprint
        row2.TeacherId = 99;
        Assert.NotEqual(hash1, GradeTeacherCorrection.Fingerprint(row2));

        row2 = CreateSampleGrade(1);
        row2.TeacherResolution = "resolved";
        Assert.NotEqual(hash1, GradeTeacherCorrection.Fingerprint(row2));

        row2 = CreateSampleGrade(1);
        row2.TeacherName = "Different";
        Assert.NotEqual(hash1, GradeTeacherCorrection.Fingerprint(row2));

        row2 = CreateSampleGrade(1);
        row2.Grade = 18.0;
        Assert.NotEqual(hash1, GradeTeacherCorrection.Fingerprint(row2));

        row2 = CreateSampleGrade(1);
        row2.Absence = "justified";
        Assert.NotEqual(hash1, GradeTeacherCorrection.Fingerprint(row2));

        row2 = CreateSampleGrade(1);
        row2.UpdatedAt = DateTime.UtcNow;
        Assert.NotEqual(hash1, GradeTeacherCorrection.Fingerprint(row2));
    }

    [Fact]
    public void OperationDescriptorMatchesSpecification()
    {
        var reviewedTarget = new ReviewedTeacherTarget(2, "New Teacher", HistoricalYear, true, 10, Cycle, true);
        var request = new GradeTeacherCorrectionRequest(
            1, HistoricalYear, Cycle, "STU1", "Math", "MATH", "EXAM_1", "1", "A",
            1, "Old Teacher", "unresolved", new DateTime(2024, 10, 2, 10, 0, 0, DateTimeKind.Utc),
            2, "New Teacher", reviewedTarget, "Correction reason", "HASH123");

        CorrectionOperation op = GradeTeacherCorrection.For(request, Cycle);
        Assert.Equal(GradeTeacherCorrection.Operation, op.Name);
        Assert.Equal(HistoricalYear, op.SchoolYear);
        Assert.Equal(Cycle, op.CycleCode);
        Assert.Equal(Capability.GradesWrite, op.Capability);
        Assert.Equal("GradeRecord", op.Target.EntityType);
        Assert.Equal("1", op.Target.EntityId);
        Assert.Equal("A", op.Target.RelatedSection);
        Assert.False(string.IsNullOrWhiteSpace(op.Target.InputDigest));
    }

    [Fact]
    public void ValidationEnforcesPositiveTeacherIdAndConsistentReviewedTarget()
    {
        var validTarget = new ReviewedTeacherTarget(2, "New Teacher", HistoricalYear, true, 10, Cycle, true);
        var validRequest = new GradeTeacherCorrectionRequest(
            1, HistoricalYear, Cycle, "STU1", "Math", "MATH", "EXAM_1", "1", "A",
            1, "Old Teacher", "unresolved", DateTime.UtcNow, 2, "New Teacher", validTarget, "Reason", "HASH");

        GradeTeacherCorrection.Validate(validRequest);

        // Invalid teacher id
        Assert.Throws<BusinessRuleException>(() => GradeTeacherCorrection.Validate(
            validRequest with { ProposedTeacherId = 0 }));

        // Blank teacher name
        Assert.Throws<BusinessRuleException>(() => GradeTeacherCorrection.Validate(
            validRequest with { ProposedTeacherName = "  " }));

        // Target mismatch
        Assert.Throws<BusinessRuleException>(() => GradeTeacherCorrection.Validate(
            validRequest with { ProposedTeacherId = 3 }));

        // Inactive target
        Assert.Throws<BusinessRuleException>(() => GradeTeacherCorrection.Validate(
            validRequest with { ReviewedTarget = validTarget with { Active = false } }));

        // Affiliation inactive
        Assert.Throws<BusinessRuleException>(() => GradeTeacherCorrection.Validate(
            validRequest with { ReviewedTarget = validTarget with { AffiliationActive = false } }));

        // Cycle mismatch
        Assert.Throws<BusinessRuleException>(() => GradeTeacherCorrection.Validate(
            validRequest with { ReviewedTarget = validTarget with { AffiliationCycleCode = "college" } }));
    }

    [Theory]
    [InlineData(Roles.Directeur, true)]
    [InlineData(Roles.Censeur, false)]
    [InlineData(Roles.Surveillant, false)]
    [InlineData("developer", false)]
    [InlineData(Roles.Specialiste, false)]
    [InlineData("Secretary", false)]
    public async Task ManagerRoleIsEnforcedForTeacherCorrection(string role, bool allowed)
    {
        var session = new TestSession(role);
        var clock = new FixedClock();
        var store = new FakeTeacherCorrectionStore();
        var guard = new AcademicWriteGuard(session, PermissiveSchoolYearCalendarSnapshot.Instance, clock);
        var service = new GradeService(new FakeGradeStore(), session, guard, null, clock, store);

        var reviewedTarget = new ReviewedTeacherTarget(2, "New Teacher", HistoricalYear, true, 10, Cycle, true);
        var request = new GradeTeacherCorrectionRequest(
            1, HistoricalYear, Cycle, "STU1", "Math", "MATH", "EXAM_1", "1", "A",
            1, "Old Teacher", "unresolved", DateTime.UtcNow, 2, "New Teacher", reviewedTarget, "Reason", "HASH123");

        var execution = new CorrectionExecution(session, clock);

        if (!allowed)
        {
            await Assert.ThrowsAsync<AuthorizationException>(() => service.GetTeacherCorrectionSnapshotAsync(1));
            await Assert.ThrowsAsync<AuthorizationException>(() => service.ListEligibleTeachersAsync(HistoricalYear, Cycle));
            return;
        }

        var snapshot = await service.GetTeacherCorrectionSnapshotAsync(1);
        Assert.NotNull(snapshot);

        var eligible = await service.ListEligibleTeachersAsync(HistoricalYear, Cycle);
        Assert.Single(eligible);

        using PendingCorrection pending = execution.Prepare(GradeTeacherCorrection.For(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);
        await confirmed.ExecuteAsync(ct => service.CorrectHistoricalGradeTeacherAsync(request, ct));

        Assert.NotNull(store.LastRequest);
        Assert.Equal(2, store.LastRequest.ProposedTeacherId);
    }

    [Fact]
    public async Task CurrentAndFutureYearsAreRefused()
    {
        var session = new TestSession(Roles.Directeur);
        var clock = new FixedClock();
        var store = new FakeTeacherCorrectionStore();
        var guard = new AcademicWriteGuard(session, PermissiveSchoolYearCalendarSnapshot.Instance, clock);
        var service = new GradeService(new FakeGradeStore(), session, guard, null, clock, store);

        var reviewedTarget = new ReviewedTeacherTarget(2, "New Teacher", CurrentYear, true, 10, Cycle, true);
        var request = new GradeTeacherCorrectionRequest(
            1, CurrentYear, Cycle, "STU1", "Math", "MATH", "EXAM_1", "1", "A",
            1, "Old Teacher", "unresolved", DateTime.UtcNow, 2, "New Teacher", reviewedTarget, "Reason", "HASH123");

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.CorrectHistoricalGradeTeacherAsync(request));
        Assert.Equal(AcademicWriteGuardErrorCodes.NonCurrentYear, ex.Code);
    }
}
