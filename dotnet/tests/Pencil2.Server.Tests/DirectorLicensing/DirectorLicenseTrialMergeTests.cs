using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Pencil2.Server.DirectorLicensing;
using Pencil2.Server.Tests.MultiSchool;
using Xunit;

namespace Pencil2.Server.Tests.DirectorLicensing;

/// <summary>
/// Stage 12B (TrialMerge): preview/commit of isolated trial work after a
/// valid handover. Identity, version, destination-approval, scope and
/// content-conflict checks run against synthetic registry rows; the
/// dataset copy runs through a fake trusted adapter whose destination
/// writes are staged so failures preserve both datasets exactly like the
/// real adapter transaction. The live Npgsql adapter test below runs only
/// against a disposable loopback PostgreSQL 19 (gated like the other
/// multi-school fixtures) and is skipped, not passed, without one.
/// </summary>
public sealed class DirectorLicenseTrialMergeTests
{
    private static readonly Guid DirectorId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid OtherDirectorId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid TenantId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid WorkspaceId = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid AssignmentId = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly Guid ArchiveId = Guid.Parse("66666666-6666-6666-6666-666666666666");
    private static readonly Guid ApprovalId = Guid.Parse("77777777-7777-7777-7777-777777777777");
    private static readonly DateTimeOffset Now = new(2027, 1, 15, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task PreviewRestoredArchiveReturnsInsertableAlreadyPresentAndConflicts()
    {
        (FakeTrialMergeStore store, FakeTrialDatasetAdapter adapter, ManualTimeProvider clock) =
            SeededFixture();
        TrialMergeService service = CreateService(store, adapter, clock);

        TrialMergePreviewResponse preview = await service.PreviewAsync(
            DirectorId, WorkspaceId, new TrialMergePreviewRequest(), CancellationToken.None);

        Assert.Equal(WorkspaceId, preview.WorkspaceId);
        Assert.Equal(TenantId, preview.TenantId);
        Assert.Equal(TrialMergeDestinationKinds.RestoredArchive, preview.DestinationKind);
        Assert.Equal(3, preview.TrialRevision);
        Assert.Equal(2, preview.AssignmentVersion);
        Assert.Equal(10, preview.DestinationVersion);
        Assert.Equal(Now.AddMinutes(15), preview.ExpiresAt);
        Assert.Equal(2, preview.InsertableCount);
        Assert.Equal(1, preview.AlreadyPresentCount);
        Assert.Equal(2, preview.ConflictCount);
        Assert.Contains(preview.Conflicts, conflict =>
            conflict.Scope == "primary" && conflict.NaturalKey == "student:3"
            && conflict.Kind == TrialMergeConflictKinds.ContentMismatch
            && conflict.DestinationPayloadHash == "hash-dst");
        Assert.Contains(preview.Conflicts, conflict =>
            conflict.Scope == "tertiary" && conflict.Kind == TrialMergeConflictKinds.ScopeMismatch);
        Assert.Single(store.Previews.Values);
        Assert.Equal(TrialMergePreviewStatuses.Preview, store.Previews.Values.Single().Status);
    }

    [Fact]
    public async Task PreviewOtherDirectorTrialReturns404WithoutTouchingAdapter()
    {
        (FakeTrialMergeStore store, FakeTrialDatasetAdapter adapter, ManualTimeProvider clock) =
            SeededFixture();
        TrialMergeService service = CreateService(store, adapter, clock);

        await ThrowsCodeAsync(
            () => service.PreviewAsync(
                OtherDirectorId, WorkspaceId, new TrialMergePreviewRequest(), CancellationToken.None),
            TrialMergeCodes.TrialNotFound, 404);
        Assert.Equal(0, adapter.DescribeCalls);
        Assert.Empty(store.Previews);
    }

    [Fact]
    public async Task PreviewWithoutDestinationApprovalFailsClosed()
    {
        (FakeTrialMergeStore store, FakeTrialDatasetAdapter adapter, ManualTimeProvider clock) =
            SeededFixture();
        store.Approval = null;
        TrialMergeService service = CreateService(store, adapter, clock);

        await ThrowsCodeAsync(
            () => service.PreviewAsync(
                DirectorId, WorkspaceId, new TrialMergePreviewRequest(), CancellationToken.None),
            TrialMergeCodes.DestinationNotApproved, 409);
        Assert.Equal(0, adapter.DescribeCalls);
        Assert.Empty(store.Previews);
    }

    [Fact]
    public async Task PreviewApprovalWithoutScopesFailsClosed()
    {
        (FakeTrialMergeStore store, FakeTrialDatasetAdapter adapter, ManualTimeProvider clock) =
            SeededFixture();
        store.Approval = store.Approval! with { AllowedScopes = [] };
        TrialMergeService service = CreateService(store, adapter, clock);

        await ThrowsCodeAsync(
            () => service.PreviewAsync(
                DirectorId, WorkspaceId, new TrialMergePreviewRequest(), CancellationToken.None),
            TrialMergeCodes.DestinationNotApproved, 409);
    }

    [Fact]
    public async Task PreviewEndedAssignmentReturns409()
    {
        (FakeTrialMergeStore store, FakeTrialDatasetAdapter adapter, ManualTimeProvider clock) =
            SeededFixture();
        store.Assignment = store.Assignment! with { Status = "Ended" };
        TrialMergeService service = CreateService(store, adapter, clock);

        await ThrowsCodeAsync(
            () => service.PreviewAsync(
                DirectorId, WorkspaceId, new TrialMergePreviewRequest(), CancellationToken.None),
            TrialMergeCodes.AssignmentNotValid, 409);
    }

    [Fact]
    public async Task PreviewGrantLicenseDoesNotOpenRestoredArchive()
    {
        (FakeTrialMergeStore store, FakeTrialDatasetAdapter adapter, ManualTimeProvider clock) =
            SeededFixture();
        store.License = store.License! with { Kind = TrialMergeLicenseKinds.Grant };
        TrialMergeService service = CreateService(store, adapter, clock);

        await ThrowsCodeAsync(
            () => service.PreviewAsync(
                DirectorId, WorkspaceId, new TrialMergePreviewRequest(), CancellationToken.None),
            TrialMergeCodes.LicenseNotValid, 409);
    }

    [Fact]
    public async Task PreviewExpiredLicenseReturns409()
    {
        (FakeTrialMergeStore store, FakeTrialDatasetAdapter adapter, ManualTimeProvider clock) =
            SeededFixture();
        store.License = store.License! with { EndsAt = Now.AddSeconds(-1) };
        TrialMergeService service = CreateService(store, adapter, clock);

        await ThrowsCodeAsync(
            () => service.PreviewAsync(
                DirectorId, WorkspaceId, new TrialMergePreviewRequest(), CancellationToken.None),
            TrialMergeCodes.LicenseNotValid, 409);
    }

    [Fact]
    public async Task PreviewUnrestoredArchiveReturns409()
    {
        (FakeTrialMergeStore store, FakeTrialDatasetAdapter adapter, ManualTimeProvider clock) =
            SeededFixture();
        store.Archive = store.Archive! with { Status = "Sealed" };
        TrialMergeService service = CreateService(store, adapter, clock);

        await ThrowsCodeAsync(
            () => service.PreviewAsync(
                DirectorId, WorkspaceId, new TrialMergePreviewRequest(), CancellationToken.None),
            TrialMergeCodes.ArchiveNotRestored, 409);
    }

    [Fact]
    public async Task PreviewDestinationVersionMovedSinceApprovalReturns409()
    {
        (FakeTrialMergeStore store, FakeTrialDatasetAdapter adapter, ManualTimeProvider clock) =
            SeededFixture();
        adapter.DestinationVersion = 11;
        TrialMergeService service = CreateService(store, adapter, clock);

        await ThrowsCodeAsync(
            () => service.PreviewAsync(
                DirectorId, WorkspaceId, new TrialMergePreviewRequest(), CancellationToken.None),
            TrialMergeCodes.DestinationVersionMismatch, 409);
        Assert.Empty(store.Previews);
    }

    [Fact]
    public async Task PreviewWrongDestinationTenantReturns422()
    {
        (FakeTrialMergeStore store, FakeTrialDatasetAdapter adapter, ManualTimeProvider clock) =
            SeededFixture();
        TrialMergeService service = CreateService(store, adapter, clock);

        await ThrowsCodeAsync(
            () => service.PreviewAsync(
                DirectorId, WorkspaceId,
                new TrialMergePreviewRequest(Guid.NewGuid()), CancellationToken.None),
            TrialMergeCodes.DestinationMismatch, 422);
    }

    [Fact]
    public async Task PreviewWithoutLocationResolverFailsClosed503()
    {
        (FakeTrialMergeStore store, FakeTrialDatasetAdapter adapter, ManualTimeProvider clock) =
            SeededFixture();
        var service = new TrialMergeService(store, adapter, locationResolver: null, clock);

        await ThrowsCodeAsync(
            () => service.PreviewAsync(
                DirectorId, WorkspaceId, new TrialMergePreviewRequest(), CancellationToken.None),
            TrialMergeCodes.DatasetUnavailable, 503);
        Assert.Empty(store.Previews);
    }

    [Fact]
    public async Task PreviewDuplicateSourceKeysFailClosed503()
    {
        (FakeTrialMergeStore store, FakeTrialDatasetAdapter adapter, ManualTimeProvider clock) =
            SeededFixture();
        adapter.ForceDuplicateSourceEntry = true;
        TrialMergeService service = CreateService(store, adapter, clock);

        await ThrowsCodeAsync(
            () => service.PreviewAsync(
                DirectorId, WorkspaceId, new TrialMergePreviewRequest(), CancellationToken.None),
            TrialMergeCodes.DatasetUnavailable, 503);
        Assert.Empty(store.Previews);
    }

    [Fact]
    public async Task CommitHappyPathPreservesDestinationAndSourceAndConvertsTrial()
    {
        (FakeTrialMergeStore store, FakeTrialDatasetAdapter adapter, ManualTimeProvider clock) =
            SeededFixture();
        TrialMergeService service = CreateService(store, adapter, clock);
        TrialMergePreviewResponse preview = await service.PreviewAsync(
            DirectorId, WorkspaceId, new TrialMergePreviewRequest(), CancellationToken.None);
        Guid operationId = Guid.NewGuid();
        Dictionary<(string, string), string> sourceBefore =
            adapter.Source.ToDictionary(pair => pair.Key, pair => pair.Value.PayloadHash);

        TrialMergeCommitResponse result = await service.CommitAsync(
            DirectorId, WorkspaceId,
            new TrialMergeCommitRequest(preview.PreviewId, operationId, SkipAllResolutions()),
            CancellationToken.None);

        Assert.Equal(TrialMergeOperationStatuses.Succeeded, result.Status);
        Assert.Equal(2, result.InsertedCount);
        Assert.Equal(1, result.SkippedExistingCount);
        Assert.Equal(2, result.SkippedConflictCount);
        Assert.Equal("hash-a", adapter.Destination[("primary", "student:1")].PayloadHash);
        Assert.Equal("hash-sec", adapter.Destination[("secondary", "section:9")].PayloadHash);
        // Reviewed conflicts keep the destination record; untouched too.
        Assert.Equal("hash-dst", adapter.Destination[("primary", "student:3")].PayloadHash);
        Assert.Equal("hash-old", adapter.Destination[("primary", "old:1")].PayloadHash);
        Assert.DoesNotContain(("tertiary", "student:7"), adapter.Destination.Keys);
        // Source preserved byte for byte at the hash level.
        Assert.Equal(sourceBefore, adapter.Source.ToDictionary(
            pair => pair.Key, pair => pair.Value.PayloadHash));
        Assert.Equal(TrialMergeTrialStatuses.Converted, store.Trial!.Status);
        Assert.Equal(5, store.Trial.Revision);
        Assert.Equal(TrialMergePreviewStatuses.Committed, store.Previews[preview.PreviewId].Status);
        Assert.Equal(TrialMergeApprovalStatuses.Consumed, store.Approval!.Status);
        Assert.Contains(store.Events, entry => entry.Kind == "TrialMergeCommitted");
    }

    [Fact]
    public async Task CommitUnresolvedConflictReturns422AndPreviewStaysUsable()
    {
        (FakeTrialMergeStore store, FakeTrialDatasetAdapter adapter, ManualTimeProvider clock) =
            SeededFixture();
        TrialMergeService service = CreateService(store, adapter, clock);
        TrialMergePreviewResponse preview = await service.PreviewAsync(
            DirectorId, WorkspaceId, new TrialMergePreviewRequest(), CancellationToken.None);

        await ThrowsCodeAsync(
            () => service.CommitAsync(
                DirectorId, WorkspaceId,
                new TrialMergeCommitRequest(
                    preview.PreviewId, Guid.NewGuid(),
                    [new TrialMergeResolutionRequest("primary", "student:3", "Skip")]),
                CancellationToken.None),
            TrialMergeCodes.UnresolvedConflicts, 422);
        Assert.Equal(TrialMergePreviewStatuses.Preview, store.Previews[preview.PreviewId].Status);
        Assert.Empty(store.Operations);

        TrialMergeCommitResponse result = await service.CommitAsync(
            DirectorId, WorkspaceId,
            new TrialMergeCommitRequest(
                preview.PreviewId, Guid.NewGuid(), SkipAllResolutions()),
            CancellationToken.None);
        Assert.Equal(TrialMergeOperationStatuses.Succeeded, result.Status);
    }

    [Fact]
    public async Task CommitInvalidResolutionsReturn422()
    {
        (FakeTrialMergeStore store, FakeTrialDatasetAdapter adapter, ManualTimeProvider clock) =
            SeededFixture();
        TrialMergeService service = CreateService(store, adapter, clock);
        TrialMergePreviewResponse preview = await service.PreviewAsync(
            DirectorId, WorkspaceId, new TrialMergePreviewRequest(), CancellationToken.None);

        // ReplaceDestination is not a permitted choice in v1.
        await ThrowsCodeAsync(
            () => service.CommitAsync(
                DirectorId, WorkspaceId,
                new TrialMergeCommitRequest(
                    preview.PreviewId, Guid.NewGuid(),
                    [
                        new TrialMergeResolutionRequest("primary", "student:3", "ReplaceDestination"),
                        new TrialMergeResolutionRequest("tertiary", "student:7", "Skip"),
                    ]),
                CancellationToken.None),
            TrialMergeCodes.InvalidResolution, 422);

        // Resolution for a non-conflicting key.
        await ThrowsCodeAsync(
            () => service.CommitAsync(
                DirectorId, WorkspaceId,
                new TrialMergeCommitRequest(
                    preview.PreviewId, Guid.NewGuid(),
                    [
                        new TrialMergeResolutionRequest("primary", "student:3", "Skip"),
                        new TrialMergeResolutionRequest("tertiary", "student:7", "Skip"),
                        new TrialMergeResolutionRequest("primary", "student:1", "Skip"),
                    ]),
                CancellationToken.None),
            TrialMergeCodes.InvalidResolution, 422);

        // Duplicate resolution keys.
        await ThrowsCodeAsync(
            () => service.CommitAsync(
                DirectorId, WorkspaceId,
                new TrialMergeCommitRequest(
                    preview.PreviewId, Guid.NewGuid(),
                    [
                        new TrialMergeResolutionRequest("primary", "student:3", "Skip"),
                        new TrialMergeResolutionRequest("primary", "student:3", "Skip"),
                        new TrialMergeResolutionRequest("tertiary", "student:7", "Skip"),
                    ]),
                CancellationToken.None),
            TrialMergeCodes.InvalidResolution, 422);
        Assert.Equal(TrialMergePreviewStatuses.Preview, store.Previews[preview.PreviewId].Status);
    }

    [Fact]
    public async Task CommitReplaySameOperationReturnsStoredResultWithoutReexecuting()
    {
        (FakeTrialMergeStore store, FakeTrialDatasetAdapter adapter, ManualTimeProvider clock) =
            SeededFixture();
        TrialMergeService service = CreateService(store, adapter, clock);
        TrialMergePreviewResponse preview = await service.PreviewAsync(
            DirectorId, WorkspaceId, new TrialMergePreviewRequest(), CancellationToken.None);
        Guid operationId = Guid.NewGuid();
        var request = new TrialMergeCommitRequest(
            preview.PreviewId, operationId, SkipAllResolutions());

        TrialMergeCommitResponse first = await service.CommitAsync(
            DirectorId, WorkspaceId, request, CancellationToken.None);
        int executionsAfterFirst = adapter.ExecuteCalls;
        int destinationCountAfterFirst = adapter.Destination.Count;

        TrialMergeCommitResponse replay = await service.CommitAsync(
            DirectorId, WorkspaceId, request, CancellationToken.None);

        Assert.Equal(first, replay);
        Assert.Equal(executionsAfterFirst, adapter.ExecuteCalls);
        Assert.Equal(destinationCountAfterFirst, adapter.Destination.Count);
        Assert.Single(store.Operations);
    }

    [Fact]
    public async Task CommitSameOperationDifferentPayloadReturns409()
    {
        (FakeTrialMergeStore store, FakeTrialDatasetAdapter adapter, ManualTimeProvider clock) =
            SeededFixture();
        TrialMergeService service = CreateService(store, adapter, clock);
        TrialMergePreviewResponse preview = await service.PreviewAsync(
            DirectorId, WorkspaceId, new TrialMergePreviewRequest(), CancellationToken.None);
        Guid operationId = Guid.NewGuid();
        await service.CommitAsync(
            DirectorId, WorkspaceId,
            new TrialMergeCommitRequest(preview.PreviewId, operationId, SkipAllResolutions()),
            CancellationToken.None);

        await ThrowsCodeAsync(
            () => service.CommitAsync(
                DirectorId, WorkspaceId,
                new TrialMergeCommitRequest(
                    preview.PreviewId, operationId,
                    [new TrialMergeResolutionRequest("primary", "student:3", "Skip")]),
                CancellationToken.None),
            TrialMergeCodes.OperationPayloadConflict, 409);
    }

    [Fact]
    public async Task CommitSecondOperationOnCommittedPreviewReturns409()
    {
        (FakeTrialMergeStore store, FakeTrialDatasetAdapter adapter, ManualTimeProvider clock) =
            SeededFixture();
        TrialMergeService service = CreateService(store, adapter, clock);
        TrialMergePreviewResponse preview = await service.PreviewAsync(
            DirectorId, WorkspaceId, new TrialMergePreviewRequest(), CancellationToken.None);
        await service.CommitAsync(
            DirectorId, WorkspaceId,
            new TrialMergeCommitRequest(
                preview.PreviewId, Guid.NewGuid(), SkipAllResolutions()),
            CancellationToken.None);

        await ThrowsCodeAsync(
            () => service.CommitAsync(
                DirectorId, WorkspaceId,
                new TrialMergeCommitRequest(
                    preview.PreviewId, Guid.NewGuid(), SkipAllResolutions()),
                CancellationToken.None),
            TrialMergeCodes.PreviewConsumed, 409);
        Assert.Single(store.Operations);
    }

    [Fact]
    public async Task CommitTrialChangedSincePreviewReturnsStaleAndSupersedesPreview()
    {
        (FakeTrialMergeStore store, FakeTrialDatasetAdapter adapter, ManualTimeProvider clock) =
            SeededFixture();
        TrialMergeService service = CreateService(store, adapter, clock);
        TrialMergePreviewResponse preview = await service.PreviewAsync(
            DirectorId, WorkspaceId, new TrialMergePreviewRequest(), CancellationToken.None);
        store.Trial = store.Trial! with { Revision = store.Trial.Revision + 1 };

        await ThrowsCodeAsync(
            () => service.CommitAsync(
                DirectorId, WorkspaceId,
                new TrialMergeCommitRequest(
                    preview.PreviewId, Guid.NewGuid(), SkipAllResolutions()),
                CancellationToken.None),
            TrialMergeCodes.PreviewStale, 409);
        Assert.Equal(
            TrialMergePreviewStatuses.Superseded, store.Previews[preview.PreviewId].Status);
        Assert.Empty(store.Operations);
        Assert.Equal(3, adapter.Destination.Count);
    }

    [Fact]
    public async Task CommitExpiredPreviewReturns409()
    {
        (FakeTrialMergeStore store, FakeTrialDatasetAdapter adapter, ManualTimeProvider clock) =
            SeededFixture();
        TrialMergeService service = CreateService(store, adapter, clock);
        TrialMergePreviewResponse preview = await service.PreviewAsync(
            DirectorId, WorkspaceId, new TrialMergePreviewRequest(), CancellationToken.None);
        clock.Advance(TimeSpan.FromMinutes(16));

        await ThrowsCodeAsync(
            () => service.CommitAsync(
                DirectorId, WorkspaceId,
                new TrialMergeCommitRequest(
                    preview.PreviewId, Guid.NewGuid(), SkipAllResolutions()),
                CancellationToken.None),
            TrialMergeCodes.PreviewExpired, 409);
        Assert.Equal(TrialMergePreviewStatuses.Expired, store.Previews[preview.PreviewId].Status);
        Assert.Empty(store.Operations);
    }

    [Fact]
    public async Task CommitOtherDirectorReturns404()
    {
        (FakeTrialMergeStore store, FakeTrialDatasetAdapter adapter, ManualTimeProvider clock) =
            SeededFixture();
        TrialMergeService service = CreateService(store, adapter, clock);
        TrialMergePreviewResponse preview = await service.PreviewAsync(
            DirectorId, WorkspaceId, new TrialMergePreviewRequest(), CancellationToken.None);

        await ThrowsCodeAsync(
            () => service.CommitAsync(
                OtherDirectorId, WorkspaceId,
                new TrialMergeCommitRequest(
                    preview.PreviewId, Guid.NewGuid(), SkipAllResolutions()),
                CancellationToken.None),
            TrialMergeCodes.PreviewNotFound, 404);
    }

    [Fact]
    public async Task CommitAdapterFailurePreservesBothDatasetsAndSameOperationRetrySucceeds()
    {
        (FakeTrialMergeStore store, FakeTrialDatasetAdapter adapter, ManualTimeProvider clock) =
            SeededFixture();
        TrialMergeService service = CreateService(store, adapter, clock);
        TrialMergePreviewResponse preview = await service.PreviewAsync(
            DirectorId, WorkspaceId, new TrialMergePreviewRequest(), CancellationToken.None);
        Guid operationId = Guid.NewGuid();
        var request = new TrialMergeCommitRequest(
            preview.PreviewId, operationId, SkipAllResolutions());
        adapter.FailNextExecuteWith = TrialMergeCodes.DatasetUnavailable;
        int destinationCountBefore = adapter.Destination.Count;

        await ThrowsCodeAsync(
            () => service.CommitAsync(DirectorId, WorkspaceId, request, CancellationToken.None),
            TrialMergeCodes.DatasetUnavailable, 503);

        Assert.Equal(destinationCountBefore, adapter.Destination.Count);
        Assert.Equal("hash-dst", adapter.Destination[("primary", "student:3")].PayloadHash);
        Assert.Equal(
            TrialMergeTrialStatuses.ConversionPending, store.Trial!.Status);
        TrialMergeOperationRecord failed = Assert.Single(store.Operations.Values);
        Assert.Equal(TrialMergeOperationStatuses.Failed, failed.Status);

        TrialMergeCommitResponse retried = await service.CommitAsync(
            DirectorId, WorkspaceId, request, CancellationToken.None);

        Assert.Equal(TrialMergeOperationStatuses.Succeeded, retried.Status);
        Assert.Equal(2, retried.InsertedCount);
        Assert.Equal(TrialMergeTrialStatuses.Converted, store.Trial.Status);
        Assert.Single(store.Operations);
        Assert.Equal(5, adapter.Destination.Count);
    }

    [Fact]
    public async Task CommitNewGenerationWithGrantLicenseSucceeds()
    {
        (FakeTrialMergeStore store, FakeTrialDatasetAdapter adapter, ManualTimeProvider clock) =
            SeededFixture();
        store.Approval = store.Approval! with
        {
            DestinationKind = TrialMergeDestinationKinds.NewGeneration,
            ArchiveId = null,
            ArchiveGeneration = null,
            ArchiveRevision = null,
        };
        store.License = store.License! with { Kind = TrialMergeLicenseKinds.Grant };
        TrialMergeService service = CreateService(store, adapter, clock);
        TrialMergePreviewResponse preview = await service.PreviewAsync(
            DirectorId, WorkspaceId, new TrialMergePreviewRequest(), CancellationToken.None);

        TrialMergeCommitResponse result = await service.CommitAsync(
            DirectorId, WorkspaceId,
            new TrialMergeCommitRequest(
                preview.PreviewId, Guid.NewGuid(), SkipAllResolutions()),
            CancellationToken.None);

        Assert.Equal(TrialMergeOperationStatuses.Succeeded, result.Status);
        Assert.Equal(2, result.InsertedCount);
    }

    [Fact]
    public async Task PreviewAdapterUnavailableFailsClosed503()
    {
        (FakeTrialMergeStore store, FakeTrialDatasetAdapter adapter, ManualTimeProvider clock) =
            SeededFixture();
        adapter.DescribeUnavailable = true;
        TrialMergeService service = CreateService(store, adapter, clock);

        await ThrowsCodeAsync(
            () => service.PreviewAsync(
                DirectorId, WorkspaceId, new TrialMergePreviewRequest(), CancellationToken.None),
            TrialMergeCodes.DatasetUnavailable, 503);
        Assert.Empty(store.Previews);
    }

    [Fact]
    public void AnalysisFingerprintsAreOrderIndependent()
    {
        var source = new TrialDatasetSnapshot("source", 1,
        [
            new TrialDatasetEntryMeta("primary", "b", "hash-b", 1),
            new TrialDatasetEntryMeta("primary", "a", "hash-a", 1),
        ]);
        var reversed = new TrialDatasetSnapshot("source", 1,
        [
            new TrialDatasetEntryMeta("primary", "a", "hash-a", 1),
            new TrialDatasetEntryMeta("primary", "b", "hash-b", 1),
        ]);
        var destination = new TrialDatasetSnapshot("destination", 1, []);

        TrialMergeAnalysis.Result first = TrialMergeAnalysis.Analyze(source, destination, ["primary"]);
        TrialMergeAnalysis.Result second =
            TrialMergeAnalysis.Analyze(reversed, destination, ["primary"]);

        Assert.Equal(first.SourceFingerprint, second.SourceFingerprint);
        Assert.Equal(first.DestinationFingerprint, second.DestinationFingerprint);
    }

    [Fact]
    public async Task HttpPreviewThenCommitEndToEndWithDirectorHeader()
    {
        (FakeTrialMergeStore store, FakeTrialDatasetAdapter adapter, ManualTimeProvider clock) =
            SeededFixture();
        await using WebApplication app = await CreateHostAsync(store, adapter, clock);
        using HttpClient client = app.GetTestServer().CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Director", DirectorId.ToString());

        using HttpResponseMessage previewResponse = await client.PostAsJsonAsync(
            $"/api/v1/director/trial-workspaces/{WorkspaceId}/merge-preview", new { });
        Assert.Equal(HttpStatusCode.OK, previewResponse.StatusCode);
        using JsonDocument previewJson =
            JsonDocument.Parse(await previewResponse.Content.ReadAsStringAsync());
        Guid previewId = previewJson.RootElement.GetProperty("previewId").GetGuid();
        Assert.Equal(2, previewJson.RootElement.GetProperty("insertableCount").GetInt32());

        string commitBody = JsonSerializer.Serialize(new
        {
            previewId,
            operationId = Guid.NewGuid(),
            resolutions = new[]
            {
                new { scope = "primary", naturalKey = "student:3", choice = "Skip" },
                new { scope = "tertiary", naturalKey = "student:7", choice = "Skip" },
            },
        });
        using HttpResponseMessage commitResponse = await client.PostAsync(
            $"/api/v1/director/trial-workspaces/{WorkspaceId}/merge-commit",
            new StringContent(commitBody, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, commitResponse.StatusCode);
        using JsonDocument commitJson =
            JsonDocument.Parse(await commitResponse.Content.ReadAsStringAsync());
        Assert.Equal("Succeeded", commitJson.RootElement.GetProperty("status").GetString());
        Assert.Equal(2, commitJson.RootElement.GetProperty("insertedCount").GetInt32());
        Assert.Equal("hash-a", adapter.Destination[("primary", "student:1")].PayloadHash);
    }

    [Fact]
    public async Task HttpPreviewAsOtherDirectorReturns404WithoutLeakingTrial()
    {
        (FakeTrialMergeStore store, FakeTrialDatasetAdapter adapter, ManualTimeProvider clock) =
            SeededFixture();
        await using WebApplication app = await CreateHostAsync(store, adapter, clock);
        using HttpClient client = app.GetTestServer().CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Director", OtherDirectorId.ToString());

        using HttpResponseMessage response = await client.PostAsJsonAsync(
            $"/api/v1/director/trial-workspaces/{WorkspaceId}/merge-preview", new { });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        string body = await response.Content.ReadAsStringAsync();
        Assert.Contains("trial_not_found", body, StringComparison.Ordinal);
        Assert.Empty(store.Previews);
    }

    [Fact]
    public async Task HttpCommitMalformedJsonReturns422()
    {
        (FakeTrialMergeStore store, FakeTrialDatasetAdapter adapter, ManualTimeProvider clock) =
            SeededFixture();
        await using WebApplication app = await CreateHostAsync(store, adapter, clock);
        using HttpClient client = app.GetTestServer().CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Director", DirectorId.ToString());

        using HttpResponseMessage response = await client.PostAsync(
            $"/api/v1/director/trial-workspaces/{WorkspaceId}/merge-commit",
            new StringContent("{not-json", Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        string body = await response.Content.ReadAsStringAsync();
        Assert.Contains("invalid_request", body, StringComparison.Ordinal);
    }

    /// <summary>
    /// Live adapter check on two independent disposable databases: insert,
    /// skip-identical, destination preservation, replay and source-change
    /// rollback. Skipped (not passed) without a loopback PostgreSQL 19.
    /// </summary>
    [MultiSchoolPostgreSqlFact]
    public async Task NpgsqlAdapterExecutesOnIndependentDatabasesAndReplayIsIdempotent()
    {
        string raw = MultiSchoolFixture.GetConfiguredBaseConnectionString()
            ?? throw new InvalidOperationException("No disposable PostgreSQL configured.");
        var adminBuilder = new NpgsqlConnectionStringBuilder(raw) { Database = "postgres" };
        string suffix = Guid.NewGuid().ToString("N")[..12];
        string sourceDatabase = $"trialmerge_src_{suffix}";
        string destinationDatabase = $"trialmerge_dst_{suffix}";
        await using NpgsqlConnection admin = new(adminBuilder.ConnectionString);
        await admin.OpenAsync();
        await ExecuteAdminAsync(admin, $"create database {sourceDatabase}");
        await ExecuteAdminAsync(admin, $"create database {destinationDatabase}");
        try
        {
            var sourceBuilder = new NpgsqlConnectionStringBuilder(raw) { Database = sourceDatabase };
            var destinationBuilder = new NpgsqlConnectionStringBuilder(raw)
                { Database = destinationDatabase };
            await using NpgsqlDataSource source =
                NpgsqlDataSource.Create(sourceBuilder.ConnectionString);
            await using NpgsqlDataSource destination =
                NpgsqlDataSource.Create(destinationBuilder.ConnectionString);
            await ExecuteSchemaAsync(source);
            await ExecuteSchemaAsync(destination);
            await SeedEntryAsync(source, "primary", "student:1", "hash-a", "{\"n\":1}");
            await SeedEntryAsync(source, "primary", "student:2", "hash-same", "{\"n\":2}");
            await SeedEntryAsync(destination, "primary", "student:2", "hash-same", "{\"n\":2}");
            await SeedEntryAsync(destination, "primary", "student:3", "hash-dst", "{\"n\":3}");

            var adapter = new NpgsqlTrialDatasetAdapter();
            TrialDatasetSnapshot sourceSnapshot = await adapter.DescribeAsync(
                new TrialDatasetLocation("source", source), CancellationToken.None);
            Assert.Equal(2, sourceSnapshot.Entries.Count);
            Assert.Equal(0, sourceSnapshot.DatasetVersion);

            Guid operationId = Guid.NewGuid();
            var plan = new TrialMergeExecutionPlan(
                operationId,
                "test-plan-fingerprint",
                [
                    new TrialDatasetInsert("primary", "student:1", "hash-a"),
                    new TrialDatasetInsert("primary", "student:2", "hash-same"),
                ]);
            var sourceLocation = new TrialDatasetLocation("source", source);
            var destinationLocation = new TrialDatasetLocation("destination", destination);

            TrialMergeExecutionResult applied = await adapter.ExecuteAsync(
                sourceLocation, destinationLocation, plan, CancellationToken.None);
            Assert.True(applied.Applied);
            Assert.False(applied.AlreadyApplied);
            Assert.Equal(1, applied.InsertedCount);
            Assert.Equal(1, applied.SkippedExistingCount);
            Assert.Equal(1, applied.DestinationVersionAfter);

            TrialMergeExecutionResult replay = await adapter.ExecuteAsync(
                sourceLocation, destinationLocation, plan, CancellationToken.None);
            Assert.True(replay.AlreadyApplied);
            Assert.Equal(1, replay.InsertedCount);

            string destinationHash = await ReadEntryHashAsync(
                destination, "primary", "student:1");
            Assert.Equal("hash-a", destinationHash);
            string preservedHash = await ReadEntryHashAsync(
                destination, "primary", "student:3");
            Assert.Equal("hash-dst", preservedHash);

            await using (NpgsqlConnection sourceConnection = source.CreateConnection())
            {
                await sourceConnection.OpenAsync();
                await using NpgsqlCommand mutate = new(
                    "update director_trial.dataset_entries set payload_hash = 'hash-x' "
                    + "where scope = 'primary' and natural_key = 'student:1'",
                    sourceConnection);
                _ = await mutate.ExecuteNonQueryAsync();
            }

            var changedPlan = new TrialMergeExecutionPlan(
                Guid.NewGuid(),
                "test-plan-fingerprint-changed",
                [new TrialDatasetInsert("primary", "student:1", "hash-a")]);
            TrialMergeExecutionResult rejected = await adapter.ExecuteAsync(
                sourceLocation, destinationLocation, changedPlan, CancellationToken.None);
            Assert.False(rejected.Applied);
            Assert.Equal("source_changed", rejected.FailureCode);
            Assert.Equal("hash-a", await ReadEntryHashAsync(destination, "primary", "student:1"));
        }
        finally
        {
            await TerminateAndDropAsync(admin, sourceDatabase);
            await TerminateAndDropAsync(admin, destinationDatabase);
        }
    }

    [Fact]
    public async Task PostPaymentConversionPendingPreviewsAndCommitsCleanly()
    {
        (FakeTrialMergeStore store, FakeTrialDatasetAdapter adapter, ManualTimeProvider clock) = SeededFixture();
        store.Trial = store.Trial! with { Status = TrialMergeTrialStatuses.ConversionPending, Revision = 4 };
        TrialMergeService service = CreateService(store, adapter, clock);

        TrialMergePreviewResponse preview = await service.PreviewAsync(
            DirectorId, WorkspaceId, new TrialMergePreviewRequest(TenantId), CancellationToken.None);
        Assert.Null(preview.ResumeOperationId);
        Assert.Equal(2, preview.InsertableCount);

        Guid opId = Guid.NewGuid();
        TrialMergeCommitResponse commit = await service.CommitAsync(
            DirectorId,
            WorkspaceId,
            new TrialMergeCommitRequest(preview.PreviewId, opId, SkipAllResolutions()),
            CancellationToken.None);
        Assert.Equal(TrialMergeOperationStatuses.Succeeded, commit.Status);
        Assert.Equal(TrialMergeTrialStatuses.Converted, store.Trial!.Status);
        Assert.Equal(TrialMergeApprovalStatuses.Consumed, store.Approval!.Status);
    }

    [Fact]
    public async Task FailedOperationWithoutMarkerRecoversPreviewWhenDestinationOrBasisChangesAndRejectsStaleRetry()
    {
        (FakeTrialMergeStore store, FakeTrialDatasetAdapter adapter, ManualTimeProvider clock) = SeededFixture();
        TrialMergeService service = CreateService(store, adapter, clock);

        TrialMergePreviewResponse first = await service.PreviewAsync(
            DirectorId, WorkspaceId, new TrialMergePreviewRequest(TenantId), CancellationToken.None);
        Guid failedOpId = Guid.NewGuid();
        adapter.FailNextExecuteWith = "destination_changed";

        await ThrowsCodeAsync(
            () => service.CommitAsync(
                DirectorId,
                WorkspaceId,
                new TrialMergeCommitRequest(first.PreviewId, failedOpId, SkipAllResolutions()),
                CancellationToken.None),
            TrialMergeCodes.DatasetChanged,
            409);

        Assert.Equal(TrialMergeTrialStatuses.ConversionPending, store.Trial!.Status);
        Assert.Equal(TrialMergeOperationStatuses.Failed, store.Operations[failedOpId].Status);

        // Destination advances and approval matches the new version; Preview must probe destination,
        // prove Absent, recover ConversionPending -> TrialActive, supersede old preview, and re-preview.
        adapter.DestinationVersion = 11;
        store.Approval = store.Approval! with { DestinationVersion = 11, Revision = store.Approval.Revision + 1 };

        TrialMergePreviewResponse recovered = await service.PreviewAsync(
            DirectorId, WorkspaceId, new TrialMergePreviewRequest(TenantId), CancellationToken.None);
        Assert.NotEqual(first.PreviewId, recovered.PreviewId);
        Assert.Null(recovered.ResumeOperationId);
        Assert.Equal(TrialMergeTrialStatuses.TrialActive, store.Trial!.Status);
        Assert.Equal(TrialMergePreviewStatuses.Superseded, store.Previews[first.PreviewId].Status);

        // Retrying the superseded failed operation ID must fail with PreviewStale (409).
        await ThrowsCodeAsync(
            () => service.CommitAsync(
                DirectorId,
                WorkspaceId,
                new TrialMergeCommitRequest(first.PreviewId, failedOpId, SkipAllResolutions()),
                CancellationToken.None),
            TrialMergeCodes.PreviewStale,
            409);

        // Committing the recovered preview converts cleanly.
        TrialMergeCommitResponse commit = await service.CommitAsync(
            DirectorId,
            WorkspaceId,
            new TrialMergeCommitRequest(recovered.PreviewId, Guid.NewGuid(), SkipAllResolutions()),
            CancellationToken.None);
        Assert.Equal(TrialMergeOperationStatuses.Succeeded, commit.Status);
        Assert.Equal(TrialMergeTrialStatuses.Converted, store.Trial!.Status);
    }

    [Fact]
    public async Task ConversionPendingWithUnreachableDestinationFailsClosedAndKeepsTrialFrozen()
    {
        (FakeTrialMergeStore store, FakeTrialDatasetAdapter adapter, ManualTimeProvider clock) = SeededFixture();
        TrialMergeService service = CreateService(store, adapter, clock);

        TrialMergePreviewResponse first = await service.PreviewAsync(
            DirectorId, WorkspaceId, new TrialMergePreviewRequest(TenantId), CancellationToken.None);
        Guid opId = Guid.NewGuid();
        adapter.FailNextExecuteWith = "destination_changed";
        await ThrowsCodeAsync(
            () => service.CommitAsync(
                DirectorId,
                WorkspaceId,
                new TrialMergeCommitRequest(first.PreviewId, opId, SkipAllResolutions()),
                CancellationToken.None),
            TrialMergeCodes.DatasetChanged,
            409);

        long frozenRevision = store.Trial!.Revision;
        adapter.ProbeUnavailable = true;
        await ThrowsCodeAsync(
            () => service.PreviewAsync(
                DirectorId, WorkspaceId, new TrialMergePreviewRequest(TenantId), CancellationToken.None),
            TrialMergeCodes.DatasetUnavailable,
            503);

        Assert.Equal(TrialMergeTrialStatuses.ConversionPending, store.Trial!.Status);
        Assert.Equal(frozenRevision, store.Trial!.Revision);
        Assert.Equal(TrialMergePreviewStatuses.Reserved, store.Previews[first.PreviewId].Status);
    }

    [Fact]
    public async Task EndedAssignmentRevokesExpiredApprovalBeforeRejectingPreview()
    {
        (FakeTrialMergeStore store, FakeTrialDatasetAdapter adapter, ManualTimeProvider clock) = SeededFixture();
        store.Assignment = store.Assignment! with { Status = "Ending", EndsAt = Now };
        TrialMergeService service = CreateService(store, adapter, clock);

        await ThrowsCodeAsync(
            () => service.PreviewAsync(
                DirectorId, WorkspaceId, new TrialMergePreviewRequest(TenantId), CancellationToken.None),
            TrialMergeCodes.AssignmentNotValid,
            409);

        Assert.Equal(TrialMergeApprovalStatuses.Revoked, store.Approval!.Status);
        Assert.Contains(store.Events, e => e.Kind == "TrialDestinationApprovalRevoked");
    }

    private static (FakeTrialMergeStore Store, FakeTrialDatasetAdapter Adapter,
        ManualTimeProvider Clock) SeededFixture()
    {
        var store = new FakeTrialMergeStore
        {
            Trial = new TrialRow(
                DirectorId, TenantId, WorkspaceId, TrialMergeTrialStatuses.TrialActive,
                Now.AddDays(-20), Now.AddDays(10), 3),
            Assignment = new TrialAssignmentRow(
                AssignmentId, DirectorId, TenantId, 42,
                TrialMergeAssignmentStatuses.Active, 2, Now.AddDays(-30), null),
            License = new TrialLicenseRow(
                DirectorId, TrialMergeLicenseKinds.Paid,
                Now.AddDays(-30), Now.AddDays(300), 5, Guid.NewGuid()),
            Archive = new TrialArchiveRow(
                ArchiveId, TenantId, 4, Now.AddDays(-90), Now, TrialMergeArchiveStatuses.Restored,
                7, null, "manifest-test"),
            Approval = new TrialDestinationApprovalRow(
                ApprovalId, TenantId, AssignmentId, ArchiveId, 4, 7,
                TrialMergeDestinationKinds.RestoredArchive, 10,
                ["primary", "secondary"], TrialMergeApprovalStatuses.Approved, 4,
                Guid.NewGuid(), Guid.NewGuid(), Now.AddDays(-1), null, null),
        };
        var adapter = new FakeTrialDatasetAdapter();
        return (store, adapter, new ManualTimeProvider(Now));
    }

    private static TrialMergeService CreateService(
        FakeTrialMergeStore store, FakeTrialDatasetAdapter adapter, ManualTimeProvider clock) =>
        new(store, adapter, new FakeTrialDatasetLocationResolver(), clock);

    private static TrialMergeResolutionRequest[] SkipAllResolutions() =>
    [
        new("primary", "student:3", "Skip"),
        new("tertiary", "student:7", "Skip"),
    ];

    private static async Task<TrialMergeException> ThrowsCodeAsync(
        Func<Task> action, string code, int httpStatus)
    {
        TrialMergeException exception =
            await Assert.ThrowsAsync<TrialMergeException>(action);
        Assert.Equal(code, exception.Code);
        Assert.Equal(httpStatus, exception.HttpStatus);
        return exception;
    }

    private static async Task<WebApplication> CreateHostAsync(
        FakeTrialMergeStore store, FakeTrialDatasetAdapter adapter, ManualTimeProvider clock)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        var module = new TrialMergeModule();
        module.Register(builder.Services, builder.Configuration);
        // Last registrations win in the service factory: inject the fakes.
        builder.Services.AddSingleton<ITrialMergeStore>(store);
        builder.Services.AddSingleton<ITrialDatasetAdapter>(adapter);
        builder.Services.AddSingleton<ITrialDatasetLocationResolver>(
            new FakeTrialDatasetLocationResolver());
        builder.Services.AddSingleton<TimeProvider>(clock);
        WebApplication app = builder.Build();
        app.Use(async (HttpContext context, Func<Task> next) =>
        {
            if (context.Request.Headers.TryGetValue("X-Test-Director", out Microsoft.Extensions.Primitives.StringValues values)
                && Guid.TryParse(values.FirstOrDefault(), out Guid directorId))
            {
                context.Items[typeof(DirectorActor)] = directorId;
            }

            await next();
        });
        module.Map(app);
        await app.StartAsync();
        return app;
    }

    private static async Task ExecuteAdminAsync(NpgsqlConnection connection, string sql)
    {
        await using NpgsqlCommand command = new(sql, connection);
        _ = await command.ExecuteNonQueryAsync();
    }

    private static async Task TerminateAndDropAsync(NpgsqlConnection admin, string database)
    {
        await ExecuteAdminAsync(
            admin,
            "select pg_terminate_backend(pid) from pg_stat_activity "
            + $"where datname = '{database}' and pid <> pg_backend_pid()");
        await ExecuteAdminAsync(admin, $"drop database if exists {database}");
    }

    private static async Task ExecuteSchemaAsync(NpgsqlDataSource dataSource)
    {
        await using NpgsqlConnection connection = dataSource.CreateConnection();
        await connection.OpenAsync();
        await using NpgsqlCommand command = new(
            NpgsqlTrialDatasetAdapter.DatasetSchemaSql, connection);
        _ = await command.ExecuteNonQueryAsync();
    }

    private static async Task SeedEntryAsync(
        NpgsqlDataSource dataSource, string scope, string naturalKey, string hash, string payloadJson)
    {
        await using NpgsqlConnection connection = dataSource.CreateConnection();
        await connection.OpenAsync();
        await using NpgsqlCommand command = new(
            "insert into director_trial.dataset_entries(scope, natural_key, payload_hash, payload_json, revision) "
            + "values(@scope, @natural_key, @payload_hash, @payload_json, 1)",
            connection);
        command.Parameters.AddWithValue("scope", scope);
        command.Parameters.AddWithValue("natural_key", naturalKey);
        command.Parameters.AddWithValue("payload_hash", hash);
        command.Parameters.AddWithValue("payload_json", payloadJson);
        _ = await command.ExecuteNonQueryAsync();
    }

    private static async Task<string> ReadEntryHashAsync(
        NpgsqlDataSource dataSource, string scope, string naturalKey)
    {
        await using NpgsqlConnection connection = dataSource.CreateConnection();
        await connection.OpenAsync();
        await using NpgsqlCommand command = new(
            "select payload_hash from director_trial.dataset_entries "
            + "where scope = @scope and natural_key = @natural_key",
            connection);
        command.Parameters.AddWithValue("scope", scope);
        command.Parameters.AddWithValue("natural_key", naturalKey);
        object? value = await command.ExecuteScalarAsync();
        return Assert.IsType<string>(value);
    }

    private sealed class ManualTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; private set; } = now;

        public void Advance(TimeSpan delta) => Now += delta;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakeTrialDatasetLocationResolver : ITrialDatasetLocationResolver
    {
        public Task<TrialDatasetLocation?> ResolveTrialSourceAsync(
            Guid workspaceId, CancellationToken ct) =>
            Task.FromResult<TrialDatasetLocation?>(new TrialDatasetLocation("source", null));

        public Task<TrialDatasetLocation?> ResolveDestinationAsync(
            Guid tenantId, TrialDestinationApprovalRow approval, CancellationToken ct) =>
            Task.FromResult<TrialDatasetLocation?>(new TrialDatasetLocation("destination", null));
    }

    private sealed class FakeTrialDatasetAdapter : ITrialDatasetAdapter
    {
        private readonly Dictionary<Guid, (string Fingerprint, int Inserted, int Skipped,
            long VersionAfter)> _markers = new();

        public Dictionary<(string Scope, string NaturalKey), TrialDatasetEntryMeta> Source { get; } =
            new()
            {
                [("primary", "student:1")] = new("primary", "student:1", "hash-a", 1),
                [("primary", "student:2")] = new("primary", "student:2", "hash-same", 1),
                [("primary", "student:3")] = new("primary", "student:3", "hash-src", 1),
                [("secondary", "section:9")] = new("secondary", "section:9", "hash-sec", 1),
                [("tertiary", "student:7")] = new("tertiary", "student:7", "hash-t", 1),
            };

        public Dictionary<(string Scope, string NaturalKey), TrialDatasetEntryMeta> Destination
        { get; private set; } = new()
        {
            [("primary", "student:2")] = new("primary", "student:2", "hash-same", 1),
            [("primary", "student:3")] = new("primary", "student:3", "hash-dst", 1),
            [("primary", "old:1")] = new("primary", "old:1", "hash-old", 1),
        };

        public long SourceVersion { get; set; } = 5;

        public long DestinationVersion { get; set; } = 10;

        public int DescribeCalls { get; private set; }

        public int ExecuteCalls { get; private set; }

        public bool DescribeUnavailable { get; set; }

        public bool ProbeUnavailable { get; set; }

        public bool ForceDuplicateSourceEntry { get; set; }

        public string? FailNextExecuteWith { get; set; }

        public Task<TrialMergeOperationMarkerState> ProbeOperationAsync(
            TrialDatasetLocation destination, Guid operationId, string expectedPlanFingerprint, CancellationToken ct)
        {
            _ = destination;
            _ = ct;
            if (ProbeUnavailable)
            {
                throw new TrialDatasetUnavailableException("fake probe unavailable");
            }

            if (!_markers.TryGetValue(operationId, out var marker))
            {
                return Task.FromResult(TrialMergeOperationMarkerState.Absent);
            }

            return Task.FromResult(string.Equals(marker.Fingerprint, expectedPlanFingerprint, StringComparison.Ordinal)
                ? TrialMergeOperationMarkerState.Applied
                : TrialMergeOperationMarkerState.Conflict);
        }

        public Task<TrialDatasetSnapshot> DescribeAsync(
            TrialDatasetLocation location, CancellationToken ct)
        {
            DescribeCalls++;
            if (DescribeUnavailable)
            {
                throw new TrialDatasetUnavailableException("fake unavailable");
            }

            if (location.LocationId == "source")
            {
                List<TrialDatasetEntryMeta> entries = Source.Values.ToList();
                if (ForceDuplicateSourceEntry)
                {
                    entries.Add(new TrialDatasetEntryMeta("primary", "student:1", "hash-a", 1));
                }

                return Task.FromResult(new TrialDatasetSnapshot("source", SourceVersion, entries));
            }

            return Task.FromResult(new TrialDatasetSnapshot(
                "destination", DestinationVersion, Destination.Values.ToList()));
        }

        public Task<TrialMergeExecutionResult> ExecuteAsync(
            TrialDatasetLocation source,
            TrialDatasetLocation destination,
            TrialMergeExecutionPlan plan,
            CancellationToken ct)
        {
            ExecuteCalls++;
            if (FailNextExecuteWith is string failureCode)
            {
                FailNextExecuteWith = null;
                return Task.FromResult(TrialMergeExecutionResult.Failed(failureCode));
            }

            if (_markers.TryGetValue(plan.OperationId, out (string Fingerprint, int Inserted,
                int Skipped, long VersionAfter) marker))
            {
                return Task.FromResult(
                    string.Equals(marker.Fingerprint, plan.PlanFingerprint, StringComparison.Ordinal)
                        ? new TrialMergeExecutionResult(
                            true, true, marker.Inserted, marker.Skipped, marker.VersionAfter, null)
                        : TrialMergeExecutionResult.Failed("operation_conflict"));
            }

            // Stage the destination copy; only a clean run replaces it.
            Dictionary<(string, string), TrialDatasetEntryMeta> staged = new(Destination);
            int inserted = 0;
            int skipped = 0;
            foreach (TrialDatasetInsert insert in plan.Inserts)
            {
                if (!Source.TryGetValue((insert.Scope, insert.NaturalKey),
                        out TrialDatasetEntryMeta? sourceEntry)
                    || sourceEntry.PayloadHash != insert.ExpectedSourceHash)
                {
                    return Task.FromResult(TrialMergeExecutionResult.Failed("source_changed"));
                }

                if (staged.TryGetValue((insert.Scope, insert.NaturalKey),
                        out TrialDatasetEntryMeta? current))
                {
                    if (current.PayloadHash != sourceEntry.PayloadHash)
                    {
                        return Task.FromResult(
                            TrialMergeExecutionResult.Failed("destination_changed"));
                    }

                    skipped++;
                }
                else
                {
                    staged[(insert.Scope, insert.NaturalKey)] = sourceEntry;
                    inserted++;
                }
            }

            Destination = staged;
            DestinationVersion++;
            _markers[plan.OperationId] =
                (plan.PlanFingerprint, inserted, skipped, DestinationVersion);
            return Task.FromResult(new TrialMergeExecutionResult(
                true, false, inserted, skipped, DestinationVersion, null));
        }
    }

    private sealed class FakeTrialMergeStore : ITrialMergeStore
    {
        public TrialRow? Trial { get; set; }

        public TrialAssignmentRow? Assignment { get; set; }

        public TrialLicenseRow? License { get; set; }

        public TrialDestinationApprovalRow? Approval { get; set; }

        public TrialArchiveRow? Archive { get; set; }

        public Dictionary<Guid, TrialMergePreviewRecord> Previews { get; } = new();

        public Dictionary<Guid, TrialMergeOperationRecord> Operations { get; } = new();

        public List<(Guid ActorId, Guid ResourceId, string Kind)> Events { get; } = new();

        public Task<ITrialMergeUnitOfWork> BeginAsync(bool write, CancellationToken ct) =>
            Task.FromResult<ITrialMergeUnitOfWork>(new FakeUnitOfWork(this));

        private sealed class FakeUnitOfWork(FakeTrialMergeStore store) : ITrialMergeUnitOfWork
        {
            public Task<TrialMergeBasis?> BasisAsync(
                Guid directorId, Guid workspaceId, bool locking, CancellationToken ct)
            {
                _ = locking;
                if (store.Trial is null
                    || store.Trial.DirectorId != directorId
                    || store.Trial.WorkspaceId != workspaceId)
                {
                    return Task.FromResult<TrialMergeBasis?>(null);
                }

                TrialDestinationApprovalRow? approval =
                    store.Approval is { Status: TrialMergeApprovalStatuses.Approved } approved
                        ? approved
                        : null;
                TrialAssignmentRow? assignment = approval is not null
                    && store.Assignment is { } candidate
                    && candidate.Id == approval.AssignmentId
                    && candidate.DirectorId == directorId
                    && candidate.TenantId == store.Trial.TenantId
                        ? candidate
                        : null;
                TrialLicenseRow? license = store.License is { } licenseRow
                    && licenseRow.DirectorId == directorId
                        ? licenseRow
                        : null;
                TrialArchiveRow? archive = approval?.ArchiveId is Guid archiveId
                    && store.Archive is { } archiveRow
                    && archiveRow.Id == archiveId
                        ? archiveRow
                        : null;
                return Task.FromResult<TrialMergeBasis?>(
                    new TrialMergeBasis(store.Trial, assignment, license, approval, archive));
            }

            public Task<TrialMergePreviewRecord?> PreviewAsync(
                Guid previewId, bool locking, CancellationToken ct)
            {
                _ = locking;
                return Task.FromResult(
                    store.Previews.TryGetValue(previewId, out TrialMergePreviewRecord? preview)
                        ? preview
                        : null);
            }

            public Task<TrialMergeOperationRecord?> OperationAsync(
                Guid operationId, CancellationToken ct) =>
                Task.FromResult(
                    store.Operations.TryGetValue(operationId, out TrialMergeOperationRecord? operation)
                        ? operation
                        : null);

            public Task<TrialDestinationApprovalRow?> ApprovalAsync(
                Guid approvalId, CancellationToken ct) =>
                Task.FromResult(
                    store.Approval is { } approval && approval.Id == approvalId ? approval : null);

            public Task InsertPreviewAsync(TrialMergePreviewRecord preview, CancellationToken ct)
            {
                store.Previews.Add(preview.Id, preview);
                store.Events.Add((preview.DirectorId, preview.Id, "TrialMergePreviewCreated"));
                return Task.CompletedTask;
            }

            public Task<bool> TryExpirePreviewAsync(Guid previewId, CancellationToken ct) =>
                Task.FromResult(TrySetPreviewStatus(
                    previewId, TrialMergePreviewStatuses.Preview, TrialMergePreviewStatuses.Expired));

            public Task<bool> TrySupersedePreviewAsync(Guid previewId, CancellationToken ct) =>
                Task.FromResult(TrySetPreviewStatus(
                    previewId, TrialMergePreviewStatuses.Preview, TrialMergePreviewStatuses.Superseded));

            public Task<bool> TryConsumePreviewAsync(
                Guid previewId, Guid operationId, DateTimeOffset now, CancellationToken ct)
            {
                if (!store.Previews.TryGetValue(previewId, out TrialMergePreviewRecord? preview)
                    || preview.Status != TrialMergePreviewStatuses.Preview
                    || preview.ExpiresAt <= now)
                {
                    return Task.FromResult(false);
                }

                store.Previews[previewId] = preview with
                {
                    Status = TrialMergePreviewStatuses.Reserved,
                    ConsumedOperationId = operationId,
                };
                return Task.FromResult(true);
            }

            public Task<Guid?> PendingOperationAsync(
                Guid directorId, Guid workspaceId, long revision, CancellationToken ct)
            {
                _ = ct;
                Guid? match = store.Operations.Values
                    .Where(op => op.DirectorId == directorId
                        && op.WorkspaceId == workspaceId
                        && op.TrialRevisionAfterFreeze == revision
                        && op.Status is TrialMergeOperationStatuses.Prepared
                            or TrialMergeOperationStatuses.Failed)
                    .Select(op => (Guid?)op.OperationId)
                    .FirstOrDefault();
                return Task.FromResult(match);
            }

            public Task<long?> TryFreezeTrialAsync(
                Guid directorId, Guid workspaceId, long expectedRevision, CancellationToken ct)
            {
                _ = ct;
                if (store.Trial is null
                    || store.Trial.DirectorId != directorId
                    || store.Trial.WorkspaceId != workspaceId
                    || store.Trial.Revision != expectedRevision)
                {
                    return Task.FromResult<long?>(null);
                }

                bool canFreezeFromPending = store.Trial.Status == TrialMergeTrialStatuses.ConversionPending
                    && !store.Operations.Values.Any(op =>
                        op.DirectorId == directorId
                        && op.WorkspaceId == workspaceId
                        && op.TrialRevisionAfterFreeze == expectedRevision
                        && op.Status is TrialMergeOperationStatuses.Prepared
                            or TrialMergeOperationStatuses.Failed
                            or TrialMergeOperationStatuses.Succeeded);

                if (store.Trial.Status is TrialMergeTrialStatuses.TrialActive
                    or TrialMergeTrialStatuses.TrialExpired
                    || canFreezeFromPending)
                {
                    store.Trial = store.Trial with
                    {
                        Status = TrialMergeTrialStatuses.ConversionPending,
                        Revision = expectedRevision + 1,
                    };
                    return Task.FromResult<long?>(expectedRevision + 1);
                }

                return Task.FromResult<long?>(null);
            }

            public Task InsertOperationAsync(
                TrialMergeOperationRecord operation, CancellationToken ct)
            {
                store.Operations.Add(operation.OperationId, operation);
                return Task.CompletedTask;
            }

            public Task<bool> CompleteOperationAsync(
                Guid operationId,
                int insertedCount,
                int skippedExistingCount,
                int skippedConflictCount,
                long destinationVersionAfter,
                DateTimeOffset now,
                CancellationToken ct)
            {
                // Validate every guard before mutating anything, mirroring
                // the single registry transaction of the Npgsql store.
                if (!store.Operations.TryGetValue(operationId, out TrialMergeOperationRecord? operation)
                    || operation.Status is not (TrialMergeOperationStatuses.Prepared
                        or TrialMergeOperationStatuses.Failed)
                    || store.Trial is null
                    || store.Trial.Status != TrialMergeTrialStatuses.ConversionPending
                    || store.Trial.Revision != operation.TrialRevisionAfterFreeze
                    || !store.Previews.TryGetValue(operation.PreviewId,
                        out TrialMergePreviewRecord? preview)
                    || preview.Status != TrialMergePreviewStatuses.Reserved
                    || preview.ConsumedOperationId != operationId
                    || store.Approval is null
                    || store.Approval.Id != preview.ApprovalId
                    || store.Approval.Revision != preview.ApprovalRevision
                    || store.Approval.Status != TrialMergeApprovalStatuses.Approved)
                {
                    return Task.FromResult(false);
                }

                store.Trial = store.Trial with
                {
                    Status = TrialMergeTrialStatuses.Converted,
                    Revision = store.Trial.Revision + 1,
                };
                store.Previews[preview.Id] = preview with
                {
                    Status = TrialMergePreviewStatuses.Committed,
                };
                store.Approval = store.Approval with
                {
                    Status = TrialMergeApprovalStatuses.Consumed,
                    ConsumedOperationId = operationId,
                    Revision = store.Approval.Revision + 1,
                };
                store.Operations[operationId] = operation with
                {
                    Status = TrialMergeOperationStatuses.Succeeded,
                    InsertedCount = insertedCount,
                    SkippedExistingCount = skippedExistingCount,
                    SkippedConflictCount = skippedConflictCount,
                    DestinationVersionAfter = destinationVersionAfter,
                    FailureCode = null,
                    CompletedAt = now,
                };
                store.Events.Add((operation.DirectorId, operation.PreviewId, "TrialMergeCommitted"));
                return Task.FromResult(true);
            }

            public Task FailOperationAsync(
                Guid operationId, string failureCode, DateTimeOffset now, CancellationToken ct)
            {
                _ = now;
                if (store.Operations.TryGetValue(operationId, out TrialMergeOperationRecord? operation)
                    && operation.Status is (TrialMergeOperationStatuses.Prepared
                        or TrialMergeOperationStatuses.Failed))
                {
                    store.Operations[operationId] = operation with
                    {
                        Status = TrialMergeOperationStatuses.Failed,
                        FailureCode = failureCode,
                    };
                }

                return Task.CompletedTask;
            }

            public Task<bool> TryRecoverFailedOperationAsync(
                Guid directorId,
                Guid workspaceId,
                long expectedTrialRevision,
                string targetTrialStatus,
                Guid previewId,
                Guid operationId,
                DateTimeOffset now,
                CancellationToken ct)
            {
                _ = now;
                _ = ct;
                if (targetTrialStatus is not (TrialMergeTrialStatuses.TrialActive or TrialMergeTrialStatuses.TrialExpired)
                    || store.Trial is null
                    || store.Trial.DirectorId != directorId
                    || store.Trial.WorkspaceId != workspaceId
                    || store.Trial.Revision != expectedTrialRevision
                    || store.Trial.Status != TrialMergeTrialStatuses.ConversionPending
                    || !store.Previews.TryGetValue(previewId, out TrialMergePreviewRecord? preview)
                    || preview.Status != TrialMergePreviewStatuses.Reserved
                    || preview.ConsumedOperationId != operationId
                    || !store.Operations.TryGetValue(operationId, out TrialMergeOperationRecord? op)
                    || op.Status is not (TrialMergeOperationStatuses.Prepared or TrialMergeOperationStatuses.Failed))
                {
                    return Task.FromResult(false);
                }

                store.Previews[previewId] = preview with { Status = TrialMergePreviewStatuses.Superseded };
                store.Operations[operationId] = op with
                {
                    Status = TrialMergeOperationStatuses.Failed,
                    FailureCode = op.FailureCode ?? "recovered_no_copy",
                };
                store.Trial = store.Trial with
                {
                    Status = targetTrialStatus,
                    Revision = expectedTrialRevision + 1,
                };
                store.Events.Add((directorId, previewId, "TrialMergeRecovered"));
                return Task.FromResult(true);
            }

            public Task<bool> TryRevokeExpiredApprovalAsync(
                Guid approvalId,
                DateTimeOffset now,
                CancellationToken ct)
            {
                _ = ct;
                if (store.Approval is null
                    || store.Approval.Id != approvalId
                    || store.Approval.Status != TrialMergeApprovalStatuses.Approved)
                {
                    return Task.FromResult(false);
                }

                Guid actor = store.Approval.ApprovedBy;
                store.Approval = store.Approval with
                {
                    Status = TrialMergeApprovalStatuses.Revoked,
                    Revision = store.Approval.Revision + 1,
                    RevokedAt = now,
                };
                store.Events.Add((actor, approvalId, "TrialDestinationApprovalRevoked"));
                return Task.FromResult(true);
            }

            public Task CommitAsync(CancellationToken ct) => Task.CompletedTask;

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;

            private bool TrySetPreviewStatus(Guid previewId, string from, string to)
            {
                if (!store.Previews.TryGetValue(previewId, out TrialMergePreviewRecord? preview)
                    || preview.Status != from)
                {
                    return false;
                }

                store.Previews[previewId] = preview with { Status = to };
                return true;
            }
        }
    }
}
