// Import-boundary ticket 04 (metadata milestone): authorized history queries.
// Covers capability authorization before any ledger read, explicit rejection of
// missing/malformed context, caller-identity scoping of the port call, minimal
// projection of own unknown-context refusal attempts and null-on-foreign-scope.
// Real SQLCipher scoping is covered by ImportBatchHistoryReaderTests.

using Pencil2.Application.Auth;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.Staff;
using Pencil2.Application.Tests.Auth;
using Pencil2.Domain.Importing;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.Application.Tests.ImportCenter;

public sealed class ImportBatchHistoryServiceTests
{
    private const string ActiveYear = "2026/2027";
    private const string OtherYear = "2025/2026";
    private const string Cycle = "secondary_collegial";
    private const string OtherCycle = "primary";

    private static readonly ActorContext Writer =
        new(11, Cycle, new HashSet<string> { Roles.Directeur });

    private static readonly ActorContext Viewer =
        new(12, Cycle, new HashSet<string> { Roles.Specialiste });

    private static readonly ActorContext BlankCycleWriter =
        new(13, " ", new HashSet<string> { Roles.Directeur });

    private static readonly DateTime StartedAt =
        new(2026, 11, 4, 9, 0, 0, DateTimeKind.Utc);

    private static readonly DateTime FinishedAt =
        new(2026, 11, 4, 9, 5, 0, DateTimeKind.Utc);

    [Fact]
    public async Task ListWithoutImportCapabilityThrowsForbiddenBeforeReadingTheLedger()
    {
        FakeHistoryReader reader = new();
        ImportBatchHistoryService service = NewService(reader, new StubActorProvider(Viewer));

        AuthorizationException error = await Assert.ThrowsAsync<AuthorizationException>(
            () => service.ListAsync());

        Assert.Equal(AuthorizationErrorCodes.Forbidden, error.Code);
        Assert.Equal(0, reader.ListCalls);
        Assert.Equal(0, reader.FindCalls);
    }

    [Fact]
    public async Task ListWhenSignedOutThrowsAuthRequiredBeforeReadingTheLedger()
    {
        FakeHistoryReader reader = new();
        ImportBatchHistoryService service = NewService(reader, new SignedOutActorProvider());

        AuthorizationException error = await Assert.ThrowsAsync<AuthorizationException>(
            () => service.ListAsync());

        Assert.Equal(AuthorizationErrorCodes.AuthRequired, error.Code);
        Assert.Equal(0, reader.ListCalls);
    }

    [Fact]
    public async Task ListWithMissingActiveYearRejectsExplicitlyBeforeReadingTheLedger()
    {
        FakeHistoryReader reader = new();
        ImportBatchHistoryService service = NewService(reader, year: null);

        StudentValidationException error =
            await Assert.ThrowsAsync<StudentValidationException>(
                () => service.ListAsync());

        Assert.Equal(AcademicWriteGuardErrorCodes.InvalidSchoolYear, error.Code);
        Assert.Equal(0, reader.ListCalls);
    }

    [Fact]
    public async Task ListWithMalformedActiveYearRejectsExplicitlyBeforeReadingTheLedger()
    {
        FakeHistoryReader reader = new();
        ImportBatchHistoryService service = NewService(reader, year: "2026-2027");

        StudentValidationException error =
            await Assert.ThrowsAsync<StudentValidationException>(
                () => service.ListAsync());

        Assert.Equal(AcademicWriteGuardErrorCodes.InvalidSchoolYear, error.Code);
        Assert.Equal(0, reader.ListCalls);
    }

    [Fact]
    public async Task ListWithBlankSessionCycleRejectsExplicitlyBeforeReadingTheLedger()
    {
        FakeHistoryReader reader = new();
        ImportBatchHistoryService service = NewService(reader, new StubActorProvider(BlankCycleWriter));

        AuthorizationException error = await Assert.ThrowsAsync<AuthorizationException>(
            () => service.ListAsync());

        Assert.Equal(AuthorizationErrorCodes.CycleRequired, error.Code);
        Assert.Equal(0, reader.ListCalls);
    }

    [Fact]
    public async Task ListScopesTheReaderCallToTheCallerAndTheActiveContext()
    {
        ImportBatchSummary expected = Summary(101);
        FakeHistoryReader reader = new() { ListResult = [expected] };
        ImportBatchHistoryService service = NewService(reader);

        IReadOnlyList<ImportBatchSummary> result = await service.ListAsync();

        ImportBatchSummary only = Assert.Single(result);
        Assert.Same(expected, only);
        Assert.Equal((Writer.UserId, ActiveYear, Cycle, ImportBatchHistoryService.DefaultListLimit), reader.ListArgs);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(5, 5)]
    [InlineData(150, 100)]
    public async Task ListClampsTheResultLimit(int requested, int expectedLimit)
    {
        FakeHistoryReader reader = new();
        ImportBatchHistoryService service = NewService(reader);

        await service.ListAsync(requested);

        Assert.Equal(expectedLimit, reader.ListArgs.MaxCount);
    }

    [Fact]
    public async Task GetReturnsTheCallersAttemptBoundToTheActiveContext()
    {
        ImportBatchSummary expected = Summary(101);
        FakeHistoryReader reader = new() { FindResult = expected };
        ImportBatchHistoryService service = NewService(reader);

        ImportBatchSummary? result = await service.GetAsync(101);

        Assert.Same(expected, result);
        Assert.Equal((101L, Writer.UserId), reader.FindArgs);
    }

    [Fact]
    public async Task GetWithExactIdAndUnknownContextReturnsOnlyTheMinimalRefusalRecord()
    {
        FakeHistoryReader reader = new()
        {
            FindResult = new ImportBatchSummary(
                Id: 55,
                Status: ImportBatchStatus.Rejected,
                StartedAtUtc: StartedAt,
                FinishedAtUtc: FinishedAt,
                Kind: "students",
                SchoolYear: null,
                CycleCode: null,
                SourceFileName: "secret.xlsx",
                ErrorCode: "STAGE_EXPIRED",
                CommittedCount: 12,
                SkippedCount: 1,
                RejectedCount: 3,
                CountUnit: "student",
                GradeBatchId: 42,
                RawCoverage: "not_captured"),
        };
        ImportBatchHistoryService service = NewService(reader);

        ImportBatchSummary? result = await service.GetAsync(55);

        Assert.NotNull(result);
        Assert.False(result.HasKnownContext);
        Assert.Equal(55, result.Id);
        Assert.Equal(ImportBatchStatus.Rejected, result.Status);
        Assert.Equal(StartedAt, result.StartedAtUtc);
        Assert.Equal(FinishedAt, result.FinishedAtUtc);
        Assert.Equal("STAGE_EXPIRED", result.ErrorCode);
        Assert.Equal("not_captured", result.RawCoverage);
        Assert.Null(result.Kind);
        Assert.Null(result.SchoolYear);
        Assert.Null(result.CycleCode);
        Assert.Null(result.SourceFileName);
        Assert.Null(result.CountUnit);
        Assert.Null(result.GradeBatchId);
        Assert.Equal(0, result.CommittedCount);
        Assert.Equal(0, result.SkippedCount);
        Assert.Equal(0, result.RejectedCount);
    }

    [Fact]
    public async Task GetWithWhitespaceBoundContextTreatsTheAttemptAsUnknownContext()
    {
        FakeHistoryReader reader = new() { FindResult = Summary(56, schoolYear: " ", cycleCode: Cycle) };
        ImportBatchHistoryService service = NewService(reader);

        ImportBatchSummary? result = await service.GetAsync(56);

        Assert.NotNull(result);
        Assert.False(result.HasKnownContext);
        Assert.Null(result.SchoolYear);
        Assert.Equal(0, result.CommittedCount);
    }

    [Fact]
    public async Task GetWithOwnAttemptBoundToAnotherYearReturnsNull()
    {
        FakeHistoryReader reader = new() { FindResult = Summary(57, schoolYear: OtherYear) };
        ImportBatchHistoryService service = NewService(reader);

        Assert.Null(await service.GetAsync(57));
    }

    [Fact]
    public async Task GetWithOwnAttemptBoundToAnotherCycleReturnsNull()
    {
        FakeHistoryReader reader = new() { FindResult = Summary(58, cycleCode: OtherCycle) };
        ImportBatchHistoryService service = NewService(reader);

        Assert.Null(await service.GetAsync(58));
    }

    [Fact]
    public async Task GetWithMissingOrForeignAttemptReturnsNull()
    {
        FakeHistoryReader reader = new() { FindResult = null };
        ImportBatchHistoryService service = NewService(reader);

        Assert.Null(await service.GetAsync(59));
    }

    [Fact]
    public async Task GetWithoutImportCapabilityThrowsForbiddenBeforeReadingTheLedger()
    {
        FakeHistoryReader reader = new();
        ImportBatchHistoryService service = NewService(reader, new StubActorProvider(Viewer));

        AuthorizationException error = await Assert.ThrowsAsync<AuthorizationException>(
            () => service.GetAsync(60));

        Assert.Equal(AuthorizationErrorCodes.Forbidden, error.Code);
        Assert.Equal(0, reader.FindCalls);
    }

    [Fact]
    public async Task GetWithNegativeBatchIdIsRejectedBeforeReadingTheLedger()
    {
        FakeHistoryReader reader = new();
        ImportBatchHistoryService service = NewService(reader);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => service.GetAsync(-1));

        Assert.Equal(0, reader.FindCalls);
    }

    private static ImportBatchHistoryService NewService(
        FakeHistoryReader reader,
        IActorProvider? actor = null,
        string? year = ActiveYear) =>
        new(actor ?? new StubActorProvider(Writer), new FixedSchoolYearProvider(year), reader);

    private static ImportBatchSummary Summary(
        long id,
        string? schoolYear = ActiveYear,
        string? cycleCode = Cycle) =>
        new(id,
            ImportBatchStatus.Succeeded,
            StartedAt,
            FinishedAt,
            Kind: "students",
            SchoolYear: schoolYear,
            CycleCode: cycleCode,
            SourceFileName: "students.xlsx",
            ErrorCode: null,
            CommittedCount: 10,
            SkippedCount: 1,
            RejectedCount: 0,
            CountUnit: "student",
            GradeBatchId: null,
            RawCoverage: "not_captured");

    private sealed class FixedSchoolYearProvider(string? activeYear) : ISchoolYearProvider
    {
        public Task<string?> GetActiveAsync(CancellationToken ct = default) =>
            Task.FromResult(activeYear);
    }

    private sealed class SignedOutActorProvider : IActorProvider
    {
        public ActorContext Current =>
            throw new AuthorizationException(AuthorizationErrorCodes.AuthRequired, string.Empty);
    }

    private sealed class FakeHistoryReader : IImportBatchHistoryReader
    {
        public int ListCalls { get; private set; }

        public int FindCalls { get; private set; }

        public (long ActorUserId, string SchoolYear, string CycleCode, int MaxCount) ListArgs { get; private set; }

        public (long BatchId, long ActorUserId) FindArgs { get; private set; }

        public IReadOnlyList<ImportBatchSummary> ListResult { get; set; } = [];

        public ImportBatchSummary? FindResult { get; set; }

        public Task<IReadOnlyList<ImportBatchSummary>> ListInScopeAsync(
            long actorUserId,
            string schoolYear,
            string cycleCode,
            int maxCount,
            CancellationToken ct = default)
        {
            ListCalls++;
            ListArgs = (actorUserId, schoolYear, cycleCode, maxCount);
            return Task.FromResult(ListResult);
        }

        public Task<ImportBatchSummary?> FindOwnAsync(
            long batchId,
            long actorUserId,
            CancellationToken ct = default)
        {
            FindCalls++;
            FindArgs = (batchId, actorUserId);
            return Task.FromResult(FindResult);
        }
    }
}
