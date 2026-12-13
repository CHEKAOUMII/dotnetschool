using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Application.Students;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.Application.Tests.Students;

public sealed class StudentFileCorrectionTests
{
    private const string HistoricalYear = "2024/2025";
    private const string CurrentSchoolYear = "2025/2026";
    private const string FutureSchoolYear = "2026/2027";
    private const string Cycle = "qualifiant";

    [Fact]
    public void ForBuildsExpectedOperationAndInputDigest()
    {
        var request = new StudentFileCorrectionRequest(
            StudentId: 42,
            StudentCode: "C123456",
            SchoolYear: HistoricalYear,
            CycleCode: Cycle,
            DocKey: "bac_cert",
            ProposedIsPresent: true,
            ExpectedUpdatedAt: new DateTime(2024, 10, 1, 12, 0, 0, DateTimeKind.Utc),
            ExpectedStateHash: "EXPECTED_STATE_HASH_ABC",
            Reason: "Official review of file documents");

        CorrectionOperation operation = StudentFileCorrection.For(request, Cycle);

        Assert.Equal("student_file.update", operation.Name);
        Assert.Equal(HistoricalYear, operation.SchoolYear);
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
            SchoolYear = HistoricalYear,
            CycleCode = Cycle,
            CreatedAt = new DateTime(2024, 9, 1, 8, 0, 0, DateTimeKind.Utc),
            UpdatedAt = new DateTime(2024, 10, 1, 8, 0, 0, DateTimeKind.Utc),
            DeletedAt = null,
        };

        string baseHash = StudentFileCorrection.Fingerprint(baseRow);
        Assert.NotNull(baseHash);

        // 1. Id change
        var diffId = new StudentFile
        {
            Id = 11, StudentId = 42, DocKey = "identity_photo", IsPresent = false,
            SchoolYear = HistoricalYear, CycleCode = Cycle, CreatedAt = baseRow.CreatedAt, UpdatedAt = baseRow.UpdatedAt, DeletedAt = null,
        };
        Assert.NotEqual(baseHash, StudentFileCorrection.Fingerprint(diffId));

        // 2. StudentId change
        var diffStudentId = new StudentFile
        {
            Id = 10, StudentId = 43, DocKey = "identity_photo", IsPresent = false,
            SchoolYear = HistoricalYear, CycleCode = Cycle, CreatedAt = baseRow.CreatedAt, UpdatedAt = baseRow.UpdatedAt, DeletedAt = null,
        };
        Assert.NotEqual(baseHash, StudentFileCorrection.Fingerprint(diffStudentId));

        // 3. DocKey change
        var diffDocKey = new StudentFile
        {
            Id = 10, StudentId = 42, DocKey = "birth_certificate", IsPresent = false,
            SchoolYear = HistoricalYear, CycleCode = Cycle, CreatedAt = baseRow.CreatedAt, UpdatedAt = baseRow.UpdatedAt, DeletedAt = null,
        };
        Assert.NotEqual(baseHash, StudentFileCorrection.Fingerprint(diffDocKey));

        // 4. IsPresent change
        var diffPresent = new StudentFile
        {
            Id = 10, StudentId = 42, DocKey = "identity_photo", IsPresent = true,
            SchoolYear = HistoricalYear, CycleCode = Cycle, CreatedAt = baseRow.CreatedAt, UpdatedAt = baseRow.UpdatedAt, DeletedAt = null,
        };
        Assert.NotEqual(baseHash, StudentFileCorrection.Fingerprint(diffPresent));

        // 5. SchoolYear change
        var diffYear = new StudentFile
        {
            Id = 10, StudentId = 42, DocKey = "identity_photo", IsPresent = false,
            SchoolYear = "2023/2024", CycleCode = Cycle, CreatedAt = baseRow.CreatedAt, UpdatedAt = baseRow.UpdatedAt, DeletedAt = null,
        };
        Assert.NotEqual(baseHash, StudentFileCorrection.Fingerprint(diffYear));

        // 6. CycleCode change
        var diffCycle = new StudentFile
        {
            Id = 10, StudentId = 42, DocKey = "identity_photo", IsPresent = false,
            SchoolYear = HistoricalYear, CycleCode = "collegial", CreatedAt = baseRow.CreatedAt, UpdatedAt = baseRow.UpdatedAt, DeletedAt = null,
        };
        Assert.NotEqual(baseHash, StudentFileCorrection.Fingerprint(diffCycle));

        // 7. CreatedAt change
        var diffCreated = new StudentFile
        {
            Id = 10, StudentId = 42, DocKey = "identity_photo", IsPresent = false,
            SchoolYear = HistoricalYear, CycleCode = Cycle, CreatedAt = baseRow.CreatedAt.AddDays(1), UpdatedAt = baseRow.UpdatedAt, DeletedAt = null,
        };
        Assert.NotEqual(baseHash, StudentFileCorrection.Fingerprint(diffCreated));

        // 8. UpdatedAt change
        var diffUpdated = new StudentFile
        {
            Id = 10, StudentId = 42, DocKey = "identity_photo", IsPresent = false,
            SchoolYear = HistoricalYear, CycleCode = Cycle, CreatedAt = baseRow.CreatedAt, UpdatedAt = baseRow.UpdatedAt.AddDays(1), DeletedAt = null,
        };
        Assert.NotEqual(baseHash, StudentFileCorrection.Fingerprint(diffUpdated));

        // 9. DeletedAt change
        var diffDeleted = new StudentFile
        {
            Id = 10, StudentId = 42, DocKey = "identity_photo", IsPresent = false,
            SchoolYear = HistoricalYear, CycleCode = Cycle, CreatedAt = baseRow.CreatedAt, UpdatedAt = baseRow.UpdatedAt,
            DeletedAt = new DateTime(2024, 11, 1, 0, 0, 0, DateTimeKind.Utc),
        };
        Assert.NotEqual(baseHash, StudentFileCorrection.Fingerprint(diffDeleted));
    }

    [Fact]
    public void FingerprintAbsentGeneratesConsistentStateHash()
    {
        string hash1 = StudentFileCorrection.FingerprintAbsent(42, HistoricalYear, Cycle, "vaccination_record");
        string hash2 = StudentFileCorrection.FingerprintAbsent(42, HistoricalYear, Cycle, "vaccination_record");
        Assert.Equal(hash1, hash2);

        string hashDifferentDoc = StudentFileCorrection.FingerprintAbsent(42, HistoricalYear, Cycle, "other_doc");
        Assert.NotEqual(hash1, hashDifferentDoc);

        string hashDifferentStudent = StudentFileCorrection.FingerprintAbsent(99, HistoricalYear, Cycle, "vaccination_record");
        Assert.NotEqual(hash1, hashDifferentStudent);
    }

    [Fact]
    public void ValidateEnforcesAllContractInvariants()
    {
        var valid = new StudentFileCorrectionRequest(
            StudentId: 42,
            StudentCode: "C123",
            SchoolYear: HistoricalYear,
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

    [Fact]
    public async Task CorrectHistoricalStudentFileAsyncValidatesHistoricalYearAndRoutesThroughGuard()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2025, 10, 15, 10, 0, 0, TimeSpan.Zero));
        var actorProvider = new FakeActorProvider(new ActorContext(
            UserId: 7,
            Username: "admin",
            Roles: new HashSet<string> { Roles.Directeur },
            CycleCode: Cycle));

        var request = new StudentFileCorrectionRequest(
            StudentId: 100,
            StudentCode: "S100",
            SchoolYear: HistoricalYear,
            CycleCode: Cycle,
            DocKey: "id_card",
            ProposedIsPresent: true,
            ExpectedUpdatedAt: null,
            ExpectedStateHash: "HASH_ABC",
            Reason: "Valid reason for file correction");
        CorrectionOperation op = StudentFileCorrection.For(request, Cycle);

        var mockGuard = new RecordingAcademicWriteGuard
        {
            ExpectedIntent = new AcademicWriteIntent(
                Capability.StudentFilesWrite,
                HistoricalYear,
                StudentId: 100,
                Operation: StudentFileCorrection.Operation,
                DocumentKey: "id_card",
                TargetDigest: op.Target.InputDigest,
                CycleCode: Cycle),
        };
        var mockStore = new RecordingStudentFileCorrectionStore();

        var service = new StudentCommandService(
            repo: new DummyStudentRepository(),
            actor: actorProvider,
            unit: new DummyUnitOfWork(),
            guard: mockGuard,
            clock: clock,
            fileCorrections: mockStore);

        using PendingCorrection pending = new CorrectionExecution(actorProvider, clock).Prepare(op);
        using ConfirmedCorrection confirmed = pending.Confirm("Valid reason for file correction");

        await confirmed.ExecuteAsync(token => service.CorrectHistoricalStudentFileAsync(request, token));

        Assert.NotNull(mockGuard.LastIntent);
        Assert.Equal(Capability.StudentFilesWrite, mockGuard.LastIntent.Capability);
        Assert.Equal(HistoricalYear, mockGuard.LastIntent.SchoolYear);
        Assert.Equal(100, mockGuard.LastIntent.StudentId);
        Assert.Equal("id_card", mockGuard.LastIntent.DocumentKey);
        Assert.Equal(StudentFileCorrection.Operation, mockGuard.LastIntent.Operation);
        Assert.Equal(op.Target.InputDigest, mockGuard.LastIntent.TargetDigest);
        Assert.Equal(Cycle, mockGuard.LastIntent.CycleCode);

        Assert.NotNull(mockStore.LastRequest);
        Assert.Equal("id_card", mockStore.LastRequest.DocKey);
    }

    [Fact]
    public async Task CorrectHistoricalStudentFileAsyncRefusesCurrentAndFutureYears()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2025, 10, 15, 10, 0, 0, TimeSpan.Zero));
        var actorProvider = new FakeActorProvider(new ActorContext(
            UserId: 7,
            Username: "admin",
            Roles: new HashSet<string> { Roles.Directeur },
            CycleCode: Cycle));

        var service = new StudentCommandService(
            repo: new DummyStudentRepository(),
            actor: actorProvider,
            unit: new DummyUnitOfWork(),
            guard: new RecordingAcademicWriteGuard(),
            clock: clock,
            fileCorrections: new RecordingStudentFileCorrectionStore());

        var currentRequest = new StudentFileCorrectionRequest(
            StudentId: 100,
            StudentCode: "S100",
            SchoolYear: CurrentSchoolYear,
            CycleCode: Cycle,
            DocKey: "id_card",
            ProposedIsPresent: true,
            ExpectedUpdatedAt: null,
            ExpectedStateHash: "HASH_ABC",
            Reason: "Reason");

        var exCurrent = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.CorrectHistoricalStudentFileAsync(currentRequest));
        Assert.Equal(AcademicWriteGuardErrorCodes.NonCurrentYear, exCurrent.Code);

        var futureRequest = currentRequest with { SchoolYear = FutureSchoolYear };
        var exFuture = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.CorrectHistoricalStudentFileAsync(futureRequest));
        Assert.Equal(AcademicWriteGuardErrorCodes.NonCurrentYear, exFuture.Code);
    }

    [Fact]
    public async Task CorrectHistoricalStudentFileAsyncRefusesCycleMismatchAndMissingCapabilities()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2025, 10, 15, 10, 0, 0, TimeSpan.Zero));
        var otherCycleActor = new FakeActorProvider(new ActorContext(
            UserId: 7,
            Username: "admin",
            Roles: new HashSet<string> { Roles.Directeur },
            CycleCode: "collegial"));

        var service = new StudentCommandService(
            repo: new DummyStudentRepository(),
            actor: otherCycleActor,
            unit: new DummyUnitOfWork(),
            guard: new RecordingAcademicWriteGuard(),
            clock: clock,
            fileCorrections: new RecordingStudentFileCorrectionStore());

        var request = new StudentFileCorrectionRequest(
            StudentId: 100,
            StudentCode: "S100",
            SchoolYear: HistoricalYear,
            CycleCode: Cycle,
            DocKey: "id_card",
            ProposedIsPresent: true,
            ExpectedUpdatedAt: null,
            ExpectedStateHash: "HASH_ABC",
            Reason: "Reason");

        await Assert.ThrowsAsync<AuthorizationException>(() =>
            service.CorrectHistoricalStudentFileAsync(request));
    }

    private sealed class FakeTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FakeActorProvider(ActorContext current) : ICorrectionSession
    {
        public ActorContext Current => current;
        public CorrectionSessionStamp CorrectionStamp { get; } = new(1, 1, HistoricalYear);
        public Task<ActorContext> GetCurrentAsync(CancellationToken ct = default) => Task.FromResult(current);
    }

    private sealed class RecordingAcademicWriteGuard : IAcademicWriteGuard
    {
        public AcademicWriteIntent? ExpectedIntent { get; init; }
        public AcademicWriteIntent? LastIntent { get; private set; }

        public AcademicWriteDecision Evaluate(AcademicWriteIntent intent)
        {
            LastIntent = intent;
            return IsExpected(intent)
                ? AcademicWriteDecision.Allowed
                : AcademicWriteDecision.Refused(
                    AuthorizationErrorCodes.Forbidden,
                    "The intent does not match the expected student file correction.");
        }

        public string Require(AcademicWriteIntent intent)
        {
            LastIntent = intent;
            if (!IsExpected(intent))
            {
                throw new AuthorizationException(
                    AuthorizationErrorCodes.Forbidden, string.Empty);
            }

            return intent.CycleCode!;
        }

        public Task EnsureWritableAsync(string schoolYear, Capability? capability = null, CancellationToken ct = default) =>
            throw new InvalidOperationException(
                "EnsureWritableAsync must not be used by the student file correction path.");

        private bool IsExpected(AcademicWriteIntent intent) =>
            ExpectedIntent is not null && intent == ExpectedIntent;
    }

    private sealed class RecordingStudentFileCorrectionStore : IStudentFileCorrectionStore
    {
        public StudentFileCorrectionRequest? LastRequest { get; private set; }

        public Task CorrectAsync(StudentFileCorrectionRequest request, CancellationToken ct = default)
        {
            LastRequest = request;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<string>> ListPersistedDocKeysAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());

        public Task<StudentFileCorrectionSnapshot?> ReadSnapshotAsync(string studentCode, string schoolYear, string cycleCode, string docKey, CancellationToken ct = default) =>
            Task.FromResult<StudentFileCorrectionSnapshot?>(null);
    }

    private sealed class DummyStudentRepository : IStudentRepository
    {
        private static InvalidOperationException Unexpected() =>
            new("DummyStudentRepository must not be called");

        public Task<(IReadOnlyList<Student> Rows, int Total)> ListPagedAsync(
            string schoolYear, string cycleCode, int pageSize, int offset, CancellationToken ct = default) =>
            throw Unexpected();

        public Task<IReadOnlyList<Student>> ListByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw Unexpected();

        public Task<IReadOnlyList<Student>> GetActiveCodesAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw Unexpected();

        public Task<Student?> GetByCodeAsync(
            string code, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw Unexpected();

        public Task<Student?> GetByIdAsync(long id, string cycleCode, CancellationToken ct = default) =>
            throw Unexpected();

        public Task<IReadOnlyList<Student>> SearchAsync(
            string schoolYear, string cycleCode, string name, string className, string code,
            CancellationToken ct = default) =>
            throw Unexpected();

        public Task<long> InsertAsync(Student student, CancellationToken ct = default) =>
            throw Unexpected();

        public Task<BulkUpsertResult> UpsertBulkAsync(
            IReadOnlyList<StudentBulkUpsert> items, string cycleCode, CancellationToken ct = default) =>
            throw Unexpected();

        public Task<int> UpdateFieldsAsync(
            long id, string cycleCode, IReadOnlyDictionary<string, object?> fields,
            CancellationToken ct = default) =>
            throw Unexpected();

        public Task<int> UpdateFieldsAsync(
            long id, string cycleCode, IReadOnlyDictionary<string, object?> fields,
            DateTime? expectedUpdatedAt,
            CancellationToken ct = default) =>
            throw Unexpected();

        public Task<int> SoftDeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default) =>
            throw Unexpected();

        public Task<int> SoftDeleteByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw Unexpected();

        public Task<StudentsByStatusResult> GetByStatusAsync(
            string schoolYear, string cycleCode, string status, string section, string searchTerm,
            CancellationToken ct = default) =>
            throw Unexpected();

        public Task<int> UpdateStatusBulkAsync(
            IReadOnlyList<(long StudentId, string Status)> items, string cycleCode,
            CancellationToken ct = default) =>
            throw Unexpected();

        public Task<IReadOnlyList<CodeIndexEntry>> ListCodeIndexAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw Unexpected();

        public Task<IReadOnlyDictionary<string, string>> ListCodeCyclesAsync(
            string schoolYear, CancellationToken ct = default) =>
            throw Unexpected();

        public Task<bool> ExistsInAnyCycleAsync(
            string studentCode, string schoolYear, CancellationToken ct = default) =>
            throw Unexpected();

        public Task<IReadOnlyList<StudentMovementRow>> ListMovementsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw Unexpected();

        public Task<MovementStats> GetMovementStatsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw Unexpected();

        public Task InsertMovementAsync(
            StudentMovement movement, CancellationToken ct = default) =>
            throw Unexpected();

        public Task<int> UpdateSectionAsync(
            long id, string cycleCode, string section, CancellationToken ct = default) =>
            throw Unexpected();

        public Task<int> UpdateStatusAsync(
            long id, string cycleCode, StudentStatus status, CancellationToken ct = default) =>
            throw Unexpected();

        public Task<IReadOnlyList<StudentFileRow>> ListFilesByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw Unexpected();

        public Task SetDocumentStatusAsync(
            string studentCode, string schoolYear, string cycleCode, string docKey, bool isPresent,
            CancellationToken ct = default) =>
            throw Unexpected();

        public Task<FilesBulkResult> UpsertFilesBulkAsync(
            IReadOnlyList<FileUpsertItem> items, string cycleCode, CancellationToken ct = default) =>
            throw Unexpected();

        public Task<int> CountTotalAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw Unexpected();

        public Task<IReadOnlyList<(string? Gender, int Count)>> CountByGenderAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw Unexpected();

        public Task<IReadOnlyList<(string? Section, int Count)>> CountBySectionAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw Unexpected();

        public Task<IReadOnlyList<(string Section, string? Level)>> ListSectionLevelsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw Unexpected();

        public Task<IReadOnlyList<string>> ListSchoolYearsAsync(CancellationToken ct = default) =>
            throw Unexpected();
    }

    private sealed class DummyUnitOfWork : IUnitOfWork
    {
        public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) => work(ct);
        public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default) => work(ct);
    }
}
