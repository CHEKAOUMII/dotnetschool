using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Pencil2.Application.Auth;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.Issuance;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Issuance;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.ImportCenter;
using Pencil2.Server.Security;
using Pencil2.Server.Tenancy;
using Pencil2.Server.Tenancy.Resources;
using Pencil2.Server.Tenancy.Routing;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Wave 4 batch 09 resources acceptance (spec T12-T14, T21, T26-T27) through the
/// synthetic two-school host: one registry reader, schools A/B on separate synthetic
/// PostgreSQL databases, identical user ids, student/section codes, cycle, session
/// school year and operation ids. Wave 3 unit/store/desktop evidence for the same
/// identifiers is listed in the batch report; these tests prove the hosted HTTP and
/// service paths compare both databases and both tenant file trees before/after.
/// </summary>
public sealed partial class HostTests
{
    private static readonly DateTimeOffset W4ResourcesFixedNow = new(2026, 12, 13, 10, 0, 0, TimeSpan.Zero);
    private const string W4ResourcesPastExpiry = "2026-12-13T09:00:00.0000000+00:00";
    private const string W4ResourcesFutureExpiry = "2026-12-13T11:00:00.0000000+00:00";

    [PostgreSql19Fact]
    public Task W4ResourcesT12FilePreviewAndTokensStayInMintingSchool() => WithSchoolsAsync(async (db, host, credentials, root) =>
    {
        using var httpA = host.GetTestClient();
        using var httpB = host.GetTestClient();
        var pilotA = await LoginSchoolAsync(httpA, "DEMO-A", db.IdA);
        var pilotB = await LoginSchoolAsync(httpB, "DEMO-B", db.IdB);
        Assert.Equal(1L, await W4ResourcesCountAsync(db.AdminA, "SELECT count(*) FROM students"));
        Assert.Equal(1L, await W4ResourcesCountAsync(db.AdminB, "SELECT count(*) FROM students"));

        byte[] workbook = W4ResourcesCreateRosterWorkbook(NameA, "W4-NEW-001");
        ImportStagedUploadResponse stagedA = await W4ResourcesStageBytesAsync(httpA, pilotA, workbook, "roster.xlsx", "massar-roster");
        string stagedDirectoryA = Path.Combine(root, db.IdA.ToString("N"), "staged-uploads");
        string stagedDirectoryB = Path.Combine(root, db.IdB.ToString("N"), "staged-uploads");
        Assert.Single(Directory.EnumerateFiles(stagedDirectoryA));
        Assert.False(Directory.Exists(stagedDirectoryB) && Directory.EnumerateFiles(stagedDirectoryB).Any());

        (HttpStatusCode previewStatus, string previewBody, MassarRosterStagedPreviewResponse? preview) =
            await W4ResourcesPreviewMassarAsync(httpA, pilotA, stagedA.UploadId);
        Assert.Equal(HttpStatusCode.OK, previewStatus);
        Assert.NotNull(preview);
        Assert.False(string.IsNullOrWhiteSpace(preview!.StageToken));
        Assert.Equal(NameA, preview.DestinationSchoolName);

        // The same upload id is unknown inside school B: no read, no preview stage.
        (HttpStatusCode foreignPreviewStatus, string foreignPreviewBody, _) =
            await W4ResourcesPreviewMassarAsync(httpB, pilotB, stagedA.UploadId);
        Assert.Equal(HttpStatusCode.NotFound, foreignPreviewStatus);
        Assert.Contains(StagedUploadAccessException.NotFoundErrorCode, foreignPreviewBody);

        // The stage token minted in A cannot be committed from B.
        (HttpStatusCode foreignCommitStatus, string foreignCommitBody) =
            await W4ResourcesCommitMassarAsync(httpB, pilotB, preview.StageToken, stagedA.UploadId, changesConfirmed: true);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, foreignCommitStatus);
        Assert.Contains(ImportErrorCodes.StageExpired, foreignCommitBody);

        // A consume/delete attempt from B is refused and leaves A's file and row intact.
        var operations = host.Services.GetRequiredService<TenantOperations>();
        var uploadStore = host.Services.GetRequiredService<IServerStagedUploadStore>();
        StagedUploadAccessException deleteRefusal = await Assert.ThrowsAsync<StagedUploadAccessException>(async () =>
            await operations.RunAsync("DEMO-B", async ct =>
                { await uploadStore.ConsumeAndDeleteAsync(stagedA.UploadId, 1, W4ResourcesSessionHash(pilotB.SessionToken!), ct); return true; },
                CancellationToken.None));
        Assert.Equal(StagedUploadAccessException.NotFoundErrorCode, deleteRefusal.ErrorCode);
        Assert.Single(Directory.EnumerateFiles(stagedDirectoryA));

        // The original upload and preview stage stay valid inside A.
        byte[] readBack = await operations.RunAsync("DEMO-A", async ct =>
        {
            await using StagedUploadClaim claim = await uploadStore.OpenVerifiedClaimAsync(
                stagedA.UploadId, 1, W4ResourcesSessionHash(pilotA.SessionToken!), CycleCodes.Collegial, Year, "massar-roster", ct);
            using var copy = new MemoryStream();
            await claim.Content.CopyToAsync(copy, ct);
            return copy.ToArray();
        }, CancellationToken.None);
        Assert.Equal(workbook, readBack);
        await W4ResourcesAssertStageClaimableAsync(host, "DEMO-A", db.IdA, preview.StageToken);

        await W4ResourcesAssertTokensStayInMintingSchoolAsync(host, db);

        Assert.Equal(1L, await W4ResourcesCountAsync(db.AdminA, "SELECT count(*) FROM students"));
        Assert.Equal(1L, await W4ResourcesCountAsync(db.AdminB, "SELECT count(*) FROM students"));
        Assert.Equal(1L, await W4ResourcesCountAsync(db.AdminA,
            "SELECT count(*) FROM server_staged_uploads WHERE upload_id = @uploadId", ("uploadId", stagedA.UploadId)));
        Assert.Equal(0L, await W4ResourcesCountAsync(db.AdminB,
            "SELECT count(*) FROM server_staged_uploads WHERE upload_id = @uploadId", ("uploadId", stagedA.UploadId)));
    });

    [PostgreSql19Fact]
    public Task W4ResourcesT13QuotaExhaustionInADoesNotBlockBAndPurgeOnlyRemovesAExpired() =>
        WithSchoolsAsync(async (db, host, _, root) =>
        {
            using var httpA = host.GetTestClient();
            using var httpB = host.GetTestClient();
            var pilotA = await LoginSchoolAsync(httpA, "DEMO-A", db.IdA);
            var pilotB = await LoginSchoolAsync(httpB, "DEMO-B", db.IdB);

            // SyntheticSchoolHost supplies no per-tenant quota knob (see batch report):
            // plant one active row that charges school A exactly its hosted per-tenant
            // budget, then prove staging in A is refused while B keeps working.
            long perTenantBudget = host.Services.GetRequiredService<TenantResourceOptions>().StagedUploadsPerTenantMaxTotalBytes;
            string quotaUploadId = Guid.NewGuid().ToString("N");
            await W4ResourcesExecuteAsync(db.AdminA, """
                INSERT INTO server_staged_uploads(upload_id,actor_user_id,session_token_hash,cycle_code,
                    school_year,target_kind,original_file_name,content_sha256,size_bytes,storage_relative_path,
                    created_at_utc,expires_at_utc,consumed)
                VALUES (@uploadId,1,'synthetic-quota-row','secondary_collegial','2026/2027','massar-roster',
                    'quota-seed.xlsx',@sha,@size,'quota-seed.stage',@created,@expires,false)
                """,
                ("uploadId", quotaUploadId), ("sha", new string('0', 64)), ("size", perTenantBudget),
                ("created", "2026-12-13T10:00:00.0000000+00:00"), ("expires", W4ResourcesFutureExpiry));
            (HttpStatusCode quotaStatus, string quotaBody) =
                await W4ResourcesStageTextRawAsync(httpA, pilotA, "quota-blocked-a", "students");
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, quotaStatus);
            Assert.Contains(StagedUploadTooLargeException.QuotaExceededErrorCode, quotaBody);
            ImportStagedUploadResponse stagedB = await W4ResourcesStageTextAsync(httpB, pilotB, "quota-ok-b", "students");
            Assert.False(string.IsNullOrWhiteSpace(stagedB.UploadId));
            await W4ResourcesExecuteAsync(db.AdminA,
                "DELETE FROM server_staged_uploads WHERE upload_id = @uploadId", ("uploadId", quotaUploadId));

            ImportStagedUploadResponse expiredA = await W4ResourcesStageTextAsync(httpA, pilotA, "w4-expired-a", "students");
            ImportStagedUploadResponse expiredB = await W4ResourcesStageTextAsync(httpB, pilotB, "w4-expired-b", "students");
            ImportStagedUploadResponse validA = await W4ResourcesStageTextAsync(httpA, pilotA, "w4-valid-a", "students");
            ImportStagedUploadResponse validB = await W4ResourcesStageTextAsync(httpB, pilotB, "w4-valid-b", "students");
            Assert.NotNull(W4ResourcesFindStagedFile(root, db.IdA, "w4-expired-a"));
            Assert.NotNull(W4ResourcesFindStagedFile(root, db.IdB, "w4-expired-b"));

            await W4ResourcesExecuteAsync(db.AdminA,
                "UPDATE server_staged_uploads SET expires_at_utc = @expiry WHERE upload_id = @uploadId",
                ("expiry", W4ResourcesPastExpiry), ("uploadId", expiredA.UploadId));
            await W4ResourcesExecuteAsync(db.AdminB,
                "UPDATE server_staged_uploads SET expires_at_utc = @expiry WHERE upload_id = @uploadId",
                ("expiry", W4ResourcesPastExpiry), ("uploadId", expiredB.UploadId));

            var purger = host.Services.GetRequiredService<TenantStagedUploadPurger>();
            IReadOnlyList<TenantBackgroundJobOutcome> purgeA =
                await purger.PurgeTenantsAsync([db.IdA], new TenantBackgroundJobOptions(MaxParallelism: 1));
            Assert.Equal(TenantBackgroundJobStatus.Succeeded, Assert.Single(purgeA).Status);
            Assert.Equal(0L, await W4ResourcesCountAsync(db.AdminA,
                "SELECT count(*) FROM server_staged_uploads WHERE upload_id = @uploadId", ("uploadId", expiredA.UploadId)));
            Assert.Null(W4ResourcesFindStagedFile(root, db.IdA, "w4-expired-a"));
            Assert.NotNull(W4ResourcesFindStagedFile(root, db.IdA, "w4-valid-a"));
            // B was not in the purge scope: its expired row and file survive untouched.
            Assert.Equal(1L, await W4ResourcesCountAsync(db.AdminB,
                "SELECT count(*) FROM server_staged_uploads WHERE upload_id = @uploadId", ("uploadId", expiredB.UploadId)));
            Assert.NotNull(W4ResourcesFindStagedFile(root, db.IdB, "w4-expired-b"));

            IReadOnlyList<TenantBackgroundJobOutcome> purgeB =
                await purger.PurgeTenantsAsync([db.IdB], new TenantBackgroundJobOptions(MaxParallelism: 1));
            Assert.Equal(TenantBackgroundJobStatus.Succeeded, Assert.Single(purgeB).Status);
            Assert.Equal(0L, await W4ResourcesCountAsync(db.AdminB,
                "SELECT count(*) FROM server_staged_uploads WHERE upload_id = @uploadId", ("uploadId", expiredB.UploadId)));
            Assert.Null(W4ResourcesFindStagedFile(root, db.IdB, "w4-expired-b"));
            Assert.NotNull(W4ResourcesFindStagedFile(root, db.IdA, "w4-valid-a"));
            Assert.NotNull(W4ResourcesFindStagedFile(root, db.IdB, "w4-valid-b"));
            Assert.Equal(1L, await W4ResourcesCountAsync(db.AdminA,
                "SELECT count(*) FROM server_staged_uploads WHERE upload_id = @uploadId", ("uploadId", validA.UploadId)));
        });

    [PostgreSql19Fact]
    public Task W4ResourcesT14DraftKeyReceiptAndLegacyKeyStayInMintingSchool() =>
        W4ResourcesWithConfiguredSchoolsAsync(async (db, host, root) =>
        {
            _ = root;
            using var httpA = host.GetTestClient();
            using var httpB = host.GetTestClient();
            var pilotA = await LoginSchoolAsync(httpA, "DEMO-A", db.IdA);
            var pilotB = await LoginSchoolAsync(httpB, "DEMO-B", db.IdB);
            var target = new DraftTarget("students-movement", CycleCodes.Collegial, Year, "new");

            DraftAccessResponse accessA = await pilotA.GetDraftAccessAsync(new DraftAccessRequest(target));
            Assert.Equal(db.IdA.ToString("N"), accessA.Institution);
            Assert.Equal(32, accessA.Key.Length);
            // Pre-migration key for school A: the configured host in this test carries
            // InstitutionId = tenant A id, so the legacy-derived key is the hosted key.
            byte[] legacyKey = W4ResourcesLegacyDraftKey(
                Guid.Parse(host.Configuration["InputProtection:DeploymentId"]!),
                db.IdA, accessA.UserId, target);
            Assert.Equal(legacyKey, accessA.Key);

            DraftAccessResponse accessB = await pilotB.GetDraftAccessAsync(new DraftAccessRequest(target));
            Assert.Equal(db.IdB.ToString("N"), accessB.Institution);
            Assert.NotEqual(accessA.Key, accessB.Key);

            string operationId = DraftOperationIds.Create(DraftOperationIds.DeriveKey(accessA.Key));
            string requestHash = new string('a', 64);
            await W4ResourcesExecuteAsync(db.AdminA, """
                INSERT INTO server_idempotency_outcomes(user_id,route_key,operation_id,request_hash,
                    is_in_flight,status_code,content_type,response_body_json,recorded_at_utc)
                VALUES (1,'students.movements.record',@operationId,@requestHash,false,200,'application/json','{}',@recorded)
                """, ("operationId", operationId), ("requestHash", requestHash),
                ("recorded", "2026-12-13T10:00:00.0000000+00:00"));
            var receipt = new DraftReceipt(operationId, requestHash);

            DraftAccessResponse appliedA = await pilotA.GetDraftAccessAsync(new DraftAccessRequest(target, receipt));
            Assert.Equal(DraftOutcome.Applied, appliedA.Outcome);
            Assert.Equal(accessA.Key, appliedA.Key);

            // The same receipt on the same workstation generation is unknown in B and
            // does not burn school A's applied outcome.
            DraftAccessResponse foreignB = await pilotB.GetDraftAccessAsync(new DraftAccessRequest(target, receipt));
            Assert.Equal(DraftOutcome.Unknown, foreignB.Outcome);
            Assert.Equal(0L, await W4ResourcesCountAsync(db.AdminB,
                "SELECT count(*) FROM server_idempotency_outcomes WHERE operation_id = @operationId", ("operationId", operationId)));

            DraftAccessResponse backInA = await pilotA.GetDraftAccessAsync(new DraftAccessRequest(target, receipt));
            Assert.Equal(DraftOutcome.Applied, backInA.Outcome);
            Assert.Equal(accessA.Key, backInA.Key);
        },
        (builder, db) =>
        {
            byte[] masterKey = new byte[32];
            Array.Fill(masterKey, (byte)0x2A);
            builder.Configuration["InputProtection:DeploymentId"] = "11111111-2222-3333-4444-555555555555";
            builder.Configuration["InputProtection:MasterKey"] = Convert.ToBase64String(masterKey);
            builder.Configuration["InputProtection:InstitutionId"] = db.IdA.ToString("N");
            builder.Configuration["InputProtection:Enabled:students-movement"] = "true";
        });

    [PostgreSql19Fact]
    public Task W4ResourcesT21BackgroundJobsOverlapCancelAndFailPerTenant() => WithSchoolsAsync(async (db, host, _, _) =>
    {
        var runner = host.Services.GetRequiredService<TenantBackgroundJobRunner>();
        var scope = host.Services.GetRequiredService<TenantOperationScope>();
        var observed = new ConcurrentDictionary<Guid, (string Database, Guid OperationId)>();
        var bothInside = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int entered = 0;
        IReadOnlyList<TenantBackgroundJobOutcome> overlapping = await runner.RunForTenantsAsync(
            [db.IdA, db.IdA, db.IdB],
            async (destination, token) =>
            {
                string database = await W4ResourcesCurrentDatabaseAsync(destination, token);
                observed[destination.TenantId] = (database, scope.OperationId);
                Assert.Equal(destination.TenantId, scope.RequireCurrent().TenantId);
                if (Interlocked.Increment(ref entered) == 2)
                {
                    bothInside.TrySetResult(true);
                }
                await bothInside.Task.WaitAsync(TimeSpan.FromSeconds(20), token);
            },
            new TenantBackgroundJobOptions(MaxParallelism: 2));
        Assert.Equal(2, overlapping.Count);
        Assert.All(overlapping, outcome => Assert.Equal(TenantBackgroundJobStatus.Succeeded, outcome.Status));
        Assert.Equal(db.SchoolADatabaseName, observed[db.IdA].Database);
        Assert.Equal(db.SchoolBDatabaseName, observed[db.IdB].Database);
        Assert.NotEqual(observed[db.IdA].OperationId, observed[db.IdB].OperationId);

        using var cancellation = new CancellationTokenSource();
        var jobStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Guid cancelledOperation = Guid.Empty;
        Task<TenantBackgroundJobOutcome> running = runner.RunForTenantAsync(
            db.IdA,
            async (destination, token) =>
            {
                cancelledOperation = scope.OperationId;
                jobStarted.TrySetResult(true);
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            },
            ct: cancellation.Token);
        await jobStarted.Task;
        cancellation.Cancel();
        TenantBackgroundJobOutcome cancelled = await running;
        Assert.Equal(TenantBackgroundJobStatus.Cancelled, cancelled.Status);
        Assert.Equal(db.IdA, cancelled.TenantId);

        // The next tenant's work starts clean: its own scope, operation and token.
        TenantBackgroundJobOutcome next = await runner.RunForTenantAsync(
            db.IdB,
            (destination, token) =>
            {
                token.ThrowIfCancellationRequested();
                Assert.Equal(db.IdB, scope.RequireCurrent().TenantId);
                Assert.NotEqual(cancelledOperation, scope.OperationId);
                return Task.CompletedTask;
            });
        Assert.Equal(TenantBackgroundJobStatus.Succeeded, next.Status);

        Guid unknownTenant = Guid.NewGuid();
        IReadOnlyList<TenantBackgroundJobOutcome> mixed = await runner.RunForTenantsAsync(
            [db.IdA, db.IdB, unknownTenant],
            (destination, token) =>
            {
                if (destination.TenantId == db.IdB)
                {
                    throw new InvalidOperationException("Synthetic Wave4 tenant failure.");
                }
                return Task.CompletedTask;
            },
            new TenantBackgroundJobOptions(MaxParallelism: 2));
        Assert.Equal(3, mixed.Count);
        Assert.Equal(TenantBackgroundJobStatus.Succeeded, mixed[0].Status);
        Assert.Equal(TenantBackgroundJobStatus.Failed, mixed[1].Status);
        Assert.Equal(nameof(InvalidOperationException), mixed[1].ErrorType);
        Assert.Equal(TenantBackgroundJobStatus.Failed, mixed[2].Status);
        Assert.Equal(TenantNotFoundException.DefaultErrorCode, mixed[2].ErrorCode);
        Assert.Equal(unknownTenant, mixed[2].TenantId);
    });

    [PostgreSql19Fact]
    public Task W4ResourcesT26ForeignFileBlockedAndUnknownFileRequiresConfirmation() => WithSchoolsAsync(async (db, host, _, _) =>
    {
        await W4ResourcesExecuteAsync(db.AdminA, """
            INSERT INTO school_identity(key,value)
            SELECT 'school_code','CODE-A' WHERE NOT EXISTS (SELECT 1 FROM school_identity WHERE key='school_code')
            """);
        await W4ResourcesExecuteAsync(db.AdminB, """
            INSERT INTO school_identity(key,value)
            SELECT 'school_code','CODE-B' WHERE NOT EXISTS (SELECT 1 FROM school_identity WHERE key='school_code')
            """);
        using var httpA = host.GetTestClient();
        using var httpB = host.GetTestClient();
        var pilotA = await LoginSchoolAsync(httpA, "DEMO-A", db.IdA);
        var pilotB = await LoginSchoolAsync(httpB, "DEMO-B", db.IdB);
        Assert.Equal(1L, await W4ResourcesCountAsync(db.AdminA, "SELECT count(*) FROM students"));
        Assert.Equal(1L, await W4ResourcesCountAsync(db.AdminB, "SELECT count(*) FROM students"));

        // A Massar file naming school B, previewed and committed inside school A, is
        // blocked at commit and changes no rows in either school.
        ImportStagedUploadResponse foreignUpload = await W4ResourcesStageBytesAsync(
            httpA, pilotA, W4ResourcesCreateRosterWorkbook(NameB, "W4-FOREIGN-001"), "roster.xlsx", "massar-roster");
        (HttpStatusCode foreignPreviewStatus, _, MassarRosterStagedPreviewResponse? foreignPreview) =
            await W4ResourcesPreviewMassarAsync(httpA, pilotA, foreignUpload.UploadId);
        Assert.Equal(HttpStatusCode.OK, foreignPreviewStatus);
        Assert.Equal(NameA, foreignPreview!.DestinationSchoolName);
        (HttpStatusCode foreignCommitStatus, string foreignCommitBody) = await W4ResourcesCommitMassarAsync(
            httpA, pilotA, foreignPreview.StageToken, foreignUpload.UploadId, changesConfirmed: true);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, foreignCommitStatus);
        Assert.Contains(ImportErrorCodes.InstitutionCodeMismatch, foreignCommitBody);
        await W4ResourcesAssertStageClaimableAsync(host, "DEMO-A", db.IdA, foreignPreview.StageToken);

        // A file with no school evidence shows the destination in the preview and is
        // refused at commit until an authorized user confirms the destination.
        ImportStagedUploadResponse unknownUpload = await W4ResourcesStageBytesAsync(
            httpA, pilotA, W4ResourcesCreateRosterWorkbook(string.Empty, "W4-UNKNOWN-001"), "roster.xlsx", "massar-roster");
        (HttpStatusCode unknownPreviewStatus, string unknownPreviewBody, MassarRosterStagedPreviewResponse? unknownPreview) =
            await W4ResourcesPreviewMassarAsync(httpA, pilotA, unknownUpload.UploadId);
        Assert.Equal(HttpStatusCode.OK, unknownPreviewStatus);
        Assert.Equal(NameA, unknownPreview!.DestinationSchoolName);
        Assert.Equal("CODE-A", unknownPreview.DestinationSchoolCode);
        (HttpStatusCode unknownCommitStatus, string unknownCommitBody) = await W4ResourcesCommitMassarAsync(
            httpA, pilotA, unknownPreview.StageToken, unknownUpload.UploadId, changesConfirmed: false);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unknownCommitStatus);
        Assert.Contains(ImportErrorCodes.InstitutionCodeMismatch, unknownCommitBody);
        _ = unknownPreviewBody;

        Assert.Equal(1L, await W4ResourcesCountAsync(db.AdminA, "SELECT count(*) FROM students"));
        Assert.Equal(1L, await W4ResourcesCountAsync(db.AdminB, "SELECT count(*) FROM students"));
        Assert.Equal(0L, await W4ResourcesCountAsync(db.AdminA,
            "SELECT count(*) FROM students WHERE code IN ('W4-FOREIGN-001','W4-UNKNOWN-001')"));
        Assert.Equal(0L, await W4ResourcesCountAsync(db.AdminB,
            "SELECT count(*) FROM students WHERE code IN ('W4-FOREIGN-001','W4-UNKNOWN-001')"));

        // The destination guard itself, evaluated inside school B's hosted scope,
        // blocks an explicit foreign code and asks for confirmation without evidence.
        var operations = host.Services.GetRequiredService<TenantOperations>();
        var guard = host.Services.GetRequiredService<TenantImportDestinationGuard>();
        TenantImportDestinationDecision blocked = await operations.RunAsync("DEMO-B", ct =>
            guard.EvaluateAsync(W4ResourcesGuardStage(new Dictionary<string, string?> { ["school_code"] = "CODE-A" }), ct),
            CancellationToken.None);
        Assert.Equal(TenantImportDestinationStatus.BlockedExplicitMismatch, blocked.Status);
        Assert.Equal("CODE-A", blocked.FileInstitutionCode);
        Assert.Equal("CODE-B", blocked.DestinationInstitutionCode);

        TenantImportDestinationDecision confirmation = await operations.RunAsync("DEMO-B", ct =>
            guard.EvaluateAsync(W4ResourcesGuardStage(new Dictionary<string, string?>()), ct),
            CancellationToken.None);
        Assert.Equal(TenantImportDestinationStatus.ConfirmationRequired, confirmation.Status);
        Assert.Equal("CODE-B", confirmation.DestinationInstitutionCode);
        Assert.Equal(NameB, confirmation.DestinationInstitutionName);
        // The refusal released the claim. Confirming this very preview as
        // Directeur must commit once in A and leave the other roster intact.
        (HttpStatusCode confirmed, _) = await W4ResourcesCommitMassarAsync(
            httpA, pilotA, unknownPreview.StageToken, unknownUpload.UploadId, changesConfirmed: true);
        Assert.Equal(HttpStatusCode.OK, confirmed);
        Assert.Equal(1L, await W4ResourcesCountAsync(db.AdminA,
            "SELECT count(*) FROM students WHERE code='W4-UNKNOWN-001'"));
        Assert.Equal(0L, await W4ResourcesCountAsync(db.AdminA,
            "SELECT count(*) FROM students WHERE code='W4-FOREIGN-001'"));
        Assert.Equal(1L, await W4ResourcesCountAsync(db.AdminB, "SELECT count(*) FROM students"));
        Assert.Equal(NameB, Assert.Single((await pilotB.ListStudentsAsync(new(Year))).Items).FullName);
    });

    [PostgreSql19Fact]
    public Task W4ResourcesT27FailingStreamStageLeavesNoPartialRowOrFile() => WithSchoolsAsync(async (db, host, _, root) =>
    {
        using var httpA = host.GetTestClient();
        using var httpB = host.GetTestClient();
        var pilotA = await LoginSchoolAsync(httpA, "DEMO-A", db.IdA);
        var pilotB = await LoginSchoolAsync(httpB, "DEMO-B", db.IdB);
        var operations = host.Services.GetRequiredService<TenantOperations>();
        var uploadStore = host.Services.GetRequiredService<IServerStagedUploadStore>();

        var logs = new W4AuditLogSink();
        host.Services.GetRequiredService<ILoggerFactory>().AddProvider(logs);
        TenantStorageUnavailableException failure = await Assert.ThrowsAsync<TenantStorageUnavailableException>(async () =>
            await operations.RunAsync("DEMO-A", ct => uploadStore.StageAsync(
                new W4ResourcesFailingStream(), "roster.xlsx", 1,
                W4ResourcesSessionHash(pilotA.SessionToken!), CycleCodes.Collegial, Year, "massar-roster", ct),
                CancellationToken.None));
        Assert.Equal(TenantStorageUnavailableException.DefaultErrorCode, failure.ErrorCode);
        Assert.Equal(TenantStorageUnavailableException.HttpStatusCode, failure.StatusCode);
        Assert.Contains($"TenantId={db.IdA} ErrorType=IOException", logs.Text, StringComparison.Ordinal);
        Assert.DoesNotContain($"TenantId={db.IdB} ErrorType=", logs.Text, StringComparison.Ordinal);

        string stagedDirectoryA = Path.Combine(root, db.IdA.ToString("N"), "staged-uploads");
        Assert.True(!Directory.Exists(stagedDirectoryA) || !Directory.EnumerateFiles(stagedDirectoryA).Any());
        Assert.Equal(0L, await W4ResourcesCountAsync(db.AdminA, "SELECT count(*) FROM server_staged_uploads"));
        Assert.Equal(0L, await W4ResourcesCountAsync(db.AdminB, "SELECT count(*) FROM server_staged_uploads"));

        // No false success was recorded, and reads plus new staging work in both schools.
        Assert.Equal(db.IdA, (await pilotA.GetMeAsync()).School?.TenantId);
        Assert.Equal(db.IdB, (await pilotB.GetMeAsync()).School?.TenantId);
        ImportStagedUploadResponse stagedA = await W4ResourcesStageTextAsync(httpA, pilotA, "after-failure-a", "students");
        ImportStagedUploadResponse stagedB = await W4ResourcesStageTextAsync(httpB, pilotB, "after-failure-b", "students");
        Assert.False(string.IsNullOrWhiteSpace(stagedA.UploadId));
        Assert.False(string.IsNullOrWhiteSpace(stagedB.UploadId));
        string readBack = await operations.RunAsync("DEMO-A", async ct =>
        {
            await using StagedUploadClaim claim = await uploadStore.OpenVerifiedClaimAsync(
                stagedA.UploadId, 1, W4ResourcesSessionHash(pilotA.SessionToken!), CycleCodes.Collegial, Year, "students", ct);
            using var copy = new MemoryStream();
            await claim.Content.CopyToAsync(copy, ct);
            return Encoding.UTF8.GetString(copy.ToArray());
        }, CancellationToken.None);
        Assert.Equal("after-failure-a", readBack);
    });

    [PostgreSql19Fact]
    public Task W4ResourcesT27PlatformQuotaBlocksNewStagingWhileReadsContinue() =>
        W4ResourcesWithConfiguredSchoolsAsync(async (db, host, root) =>
        {
            using var httpA = host.GetTestClient();
            using var httpB = host.GetTestClient();
            var pilotA = await LoginSchoolAsync(httpA, "DEMO-A", db.IdA);
            var pilotB = await LoginSchoolAsync(httpB, "DEMO-B", db.IdB);

            ImportStagedUploadResponse stagedA = await W4ResourcesStageTextAsync(httpA, pilotA, "12345678", "students");
            Assert.Equal(10L, host.Services.GetRequiredService<TenantResourceOptions>().StagedUploadsPlatformMaxTotalBytes);
            (HttpStatusCode quotaStatus, string quotaBody) =
                await W4ResourcesStageTextRawAsync(httpB, pilotB, "12345678", "students");
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, quotaStatus);
            Assert.Contains(StagedUploadTooLargeException.QuotaExceededErrorCode, quotaBody);
            Assert.Equal(0L, await W4ResourcesCountAsync(db.AdminB,
                "SELECT count(*) FROM server_staged_uploads"));

            ImportStagedUploadResponse smallB = await W4ResourcesStageTextAsync(httpB, pilotB, "12", "students");
            Assert.False(string.IsNullOrWhiteSpace(smallB.UploadId));
            Assert.Single(Directory.EnumerateFiles(Path.Combine(root, db.IdB.ToString("N"), "staged-uploads")));

            // Verified reads and ordinary requests continue while the platform cap is full.
            var operations = host.Services.GetRequiredService<TenantOperations>();
            var uploadStore = host.Services.GetRequiredService<IServerStagedUploadStore>();
            string readBack = await operations.RunAsync("DEMO-A", async ct =>
            {
                await using StagedUploadClaim claim = await uploadStore.OpenVerifiedClaimAsync(
                    stagedA.UploadId, 1, W4ResourcesSessionHash(pilotA.SessionToken!), CycleCodes.Collegial, Year, "students", ct);
                using var copy = new MemoryStream();
                await claim.Content.CopyToAsync(copy, ct);
                return Encoding.UTF8.GetString(copy.ToArray());
            }, CancellationToken.None);
            Assert.Equal("12345678", readBack);
            Assert.Equal(db.IdA, (await pilotA.GetMeAsync()).School?.TenantId);
            Assert.Equal(db.IdB, (await pilotB.GetMeAsync()).School?.TenantId);
        },
        (builder, _) => builder.Services.Configure<StagedUploadOptions>(options =>
        {
            options.MaxTotalBytes = 10;
            options.MaxFileSizeBytes = 1_000_000;
        }));

    private static async Task W4ResourcesAssertTokensStayInMintingSchoolAsync(WebApplication host, MultiSchoolFixture db)
    {
        var operations = host.Services.GetRequiredService<TenantOperations>();
        var accessor = host.Services.GetRequiredService<ServerRequestContextAccessor>();
        var previewTokens = host.Services.GetRequiredService<CalculationPreviewTokenService>();
        var correctionTokens = host.Services.GetRequiredService<IServerCorrectionTokenService>();
        AcademicGradingSnapshot snapshot = W4ResourcesSnapshot("100");
        CalculationIssuanceRecord record = W4ResourcesRecord(snapshot);
        ServerRequestContext currentContext = W4ResourcesRequestContext(Year);

        string previewToken = await operations.RunAsync("DEMO-A", ct =>
        {
            using var scope = accessor.BeginScope(currentContext);
            return Task.FromResult(previewTokens.Issue(currentContext, snapshot, "100").Token);
        }, CancellationToken.None);
        BusinessRuleException previewRefusal = await Assert.ThrowsAsync<BusinessRuleException>(async () =>
            await operations.RunAsync("DEMO-B", ct =>
            {
                using var scope = accessor.BeginScope(W4ResourcesRequestContext(Year));
                previewTokens.Validate(previewToken, W4ResourcesRequestContext(Year), record);
                return Task.FromResult(true);
            }, CancellationToken.None));
        Assert.Equal(CalculationPreviewTokenService.PreviewMismatchCode, previewRefusal.Code);
        await operations.RunAsync("DEMO-A", ct =>
        {
            using var scope = accessor.BeginScope(currentContext);
            previewTokens.Validate(previewToken, currentContext, record);
            return Task.FromResult(true);
        }, CancellationToken.None);

        var operation = new CorrectionOperation(
            Name: "grades.correction",
            SchoolYear: "2025/2026",
            CycleCode: CycleCodes.Collegial,
            Capability: Capability.GradesWrite,
            Target: new CorrectionTarget("Grade", "student-100"));
        const string reason = "Synthetic Wave4 correction reason.";
        ServerRequestContext historical = W4ResourcesRequestContext("2025/2026");
        string correctionToken = await operations.RunAsync("DEMO-A", ct =>
        {
            using var scope = accessor.BeginScope(historical);
            return Task.FromResult(correctionTokens.Prepare(operation, reason).Token);
        }, CancellationToken.None);
        bool actionRan = false;
        BusinessRuleException correctionRefusal = await Assert.ThrowsAsync<BusinessRuleException>(async () =>
            await operations.RunAsync("DEMO-B", async ct =>
            {
                using var scope = accessor.BeginScope(W4ResourcesRequestContext("2025/2026"));
                return await correctionTokens.ExecuteWithConfirmedCorrectionAsync(
                    new ConfirmedCorrectionEnvelope(correctionToken, reason), operation,
                    token2 => { actionRan = true; return Task.FromResult(1); }, ct);
            }, CancellationToken.None));
        Assert.Equal("CORRECTION_TOKEN_MISMATCH", correctionRefusal.Code);
        Assert.False(actionRan);
        int executed = await operations.RunAsync("DEMO-A", async ct =>
        {
            using var scope = accessor.BeginScope(historical);
            return await correctionTokens.ExecuteWithConfirmedCorrectionAsync(
                new ConfirmedCorrectionEnvelope(correctionToken, reason), operation,
                token2 => { actionRan = true; return Task.FromResult(42); }, ct);
        }, CancellationToken.None);
        Assert.Equal(42, executed);
        Assert.True(actionRan);
        _ = db;
    }

    private static async Task W4ResourcesWithConfiguredSchoolsAsync(
        Func<MultiSchoolFixture, WebApplication, string, Task> check,
        Action<WebApplicationBuilder, MultiSchoolFixture> configure)
    {
        await using var db = await MultiSchoolFixture.CreateAsync();
        var credentials = new TestCredentials(db.SchoolA, db.SchoolB);
        var root = Directory.CreateTempSubdirectory("pencil2-synthetic-w4-");
        WebApplication? host = null;
        try
        {
            var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.WebHost.UseTestServer();
            builder.Configuration["InputProtection:DeploymentId"] = Guid.NewGuid().ToString();
            builder.Configuration["InputProtection:MasterKey"] = Convert.ToBase64String(
                System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
            builder.Configuration["InputProtection:Enabled:students-movement"] = "true";
            builder.Logging.ClearProviders();
            builder.Services.AddSingleton<TimeProvider>(new FixedClock());
            configure(builder, db);
            host = SyntheticSchoolHost.Build(builder, db.RegistryReader, credentials, root.FullName);
            await host.StartAsync();
            await RegisterAsync(db.RegistryAdmin, db.IdA, "DEMO-A", db.SchoolA, "ref-a");
            await RegisterAsync(db.RegistryAdmin, db.IdB, "DEMO-B", db.SchoolB, "ref-b");
            string hash = host.Services.GetRequiredService<IPasswordHasher>().Hash(Password);
            await PrepareSchoolAsync(db.AdminA, NameA, "logo-a", hash);
            await PrepareSchoolAsync(db.AdminB, NameB, "logo-b", hash);
            await check(db, host, root.FullName);
        }
        finally
        {
            if (host is not null)
            {
                await host.DisposeAsync();
            }
            root.Delete(recursive: true);
        }
    }

    private static void W4ResourcesAddSchoolHeaders(HttpRequestMessage request, Pencil2HttpPilotClient pilot, string? operationId = null)
    {
        request.Headers.Add(Pencil2HttpHeaders.SchoolCode, pilot.SchoolCode!);
        request.Headers.Add(Pencil2HttpHeaders.SessionToken, pilot.SessionToken!);
        request.Headers.Add(Pencil2HttpHeaders.CycleCode, CycleCodes.Collegial);
        request.Headers.Add(Pencil2HttpHeaders.SchoolYear, Year);
        request.Headers.Add(Pencil2HttpHeaders.AppVersion, pilot.AppVersion);
        if (operationId is not null)
        {
            request.Headers.Add(Pencil2HttpHeaders.OperationId, operationId);
        }
    }

    private static async Task<ImportStagedUploadResponse> W4ResourcesStageBytesAsync(
        HttpClient http, Pencil2HttpPilotClient pilot, byte[] bytes, string fileName, string targetKind)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post,
            $"/api/v1/imports/stage?schoolYear={Uri.EscapeDataString(Year)}&targetKind={Uri.EscapeDataString(targetKind)}&fileName={Uri.EscapeDataString(fileName)}")
        { Content = new ByteArrayContent(bytes) };
        W4ResourcesAddSchoolHeaders(request, pilot);
        using var response = await http.SendAsync(request);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<ImportStagedUploadResponse>())!;
    }

    private static Task<ImportStagedUploadResponse> W4ResourcesStageTextAsync(
        HttpClient http, Pencil2HttpPilotClient pilot, string payload, string targetKind) =>
        W4ResourcesStageBytesAsync(http, pilot, Encoding.UTF8.GetBytes(payload), "sample.csv", targetKind);

    private static async Task<(HttpStatusCode Status, string Body)> W4ResourcesStageTextRawAsync(
        HttpClient http, Pencil2HttpPilotClient pilot, string payload, string targetKind)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post,
            $"/api/v1/imports/stage?schoolYear={Uri.EscapeDataString(Year)}&targetKind={Uri.EscapeDataString(targetKind)}&fileName=sample.csv")
        { Content = new StringContent(payload) };
        W4ResourcesAddSchoolHeaders(request, pilot);
        using var response = await http.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static async Task<(HttpStatusCode Status, string Body, MassarRosterStagedPreviewResponse? Preview)>
        W4ResourcesPreviewMassarAsync(HttpClient http, Pencil2HttpPilotClient pilot, string uploadId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/imports/massar-roster/preview")
        {
            Content = JsonContent.Create(new MassarRosterStagedPreviewRequest(
                uploadId, SchoolYear: Year, CycleCode: CycleCodes.Collegial))
        };
        W4ResourcesAddSchoolHeaders(request, pilot);
        using var response = await http.SendAsync(request);
        string body = await response.Content.ReadAsStringAsync();
        MassarRosterStagedPreviewResponse? preview = response.IsSuccessStatusCode
            ? JsonSerializer.Deserialize<MassarRosterStagedPreviewResponse>(body, JsonSerializerOptions.Web)
            : null;
        return (response.StatusCode, body, preview);
    }

    private static async Task<(HttpStatusCode Status, string Body)> W4ResourcesCommitMassarAsync(
        HttpClient http, Pencil2HttpPilotClient pilot, string stageToken, string uploadId, bool changesConfirmed)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/imports/massar-roster/commit")
        {
            Content = JsonContent.Create(new MassarRosterStagedCommitRequest(
                stageToken, uploadId, ChangesConfirmed: changesConfirmed,
                SchoolYear: Year, CycleCode: CycleCodes.Collegial))
        };
        W4ResourcesAddSchoolHeaders(request, pilot, Guid.NewGuid().ToString("N"));
        using var response = await http.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static async Task W4ResourcesAssertStageClaimableAsync(
        WebApplication host, string loginCode, Guid tenantId, string stageToken)
    {
        var operations = host.Services.GetRequiredService<TenantOperations>();
        var stages = host.Services.GetRequiredService<ImportStageStore>();
        bool claimed = await operations.RunAsync(loginCode, ct =>
        {
            ImportStage? stage = stages.Claim(new ImportStageToken(stageToken), out string? error);
            Assert.Null(error);
            Assert.NotNull(stage);
            Assert.Equal(tenantId, stage!.TenantId);
            stages.Release(new ImportStageToken(stageToken));
            return Task.FromResult(true);
        }, CancellationToken.None);
        Assert.True(claimed);
    }

    private static string? W4ResourcesFindStagedFile(string root, Guid tenantId, string marker)
    {
        string directory = Path.Combine(root, tenantId.ToString("N"), "staged-uploads");
        return Directory.Exists(directory)
            ? Directory.EnumerateFiles(directory).FirstOrDefault(path => File.ReadAllText(path) == marker)
            : null;
    }

    private static string W4ResourcesSessionHash(string rawToken) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawToken)));

    private static async Task<long> W4ResourcesCountAsync(string admin, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(admin);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach ((string name, object value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }
        return Assert.IsType<long>(await command.ExecuteScalarAsync());
    }

    private static async Task W4ResourcesExecuteAsync(string admin, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(admin);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach ((string name, object value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<string> W4ResourcesCurrentDatabaseAsync(TenantDestination destination, CancellationToken ct)
    {
        await using var connection = destination.DataSource.CreateConnection();
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT current_database()";
        return (string)(await command.ExecuteScalarAsync(ct))!;
    }

    private static byte[] W4ResourcesCreateRosterWorkbook(string institutionName, string studentCode)
    {
        using XLWorkbook workbook = new();
        IXLWorksheet sheet = workbook.AddWorksheet("roster");
        sheet.Cell(1, 1).Value = "السنة الدراسية";
        sheet.Cell(1, 2).Value = Year;
        sheet.Cell(2, 1).Value = "المؤسسة";
        if (!string.IsNullOrWhiteSpace(institutionName))
        {
            sheet.Cell(2, 2).Value = institutionName;
        }
        string[] headers = ["code", "familyName", "firstName", "section", "level"];
        for (int column = 0; column < headers.Length; column++)
        {
            sheet.Cell(3, column + 1).Value = headers[column];
        }
        sheet.Cell(4, 1).Value = studentCode;
        sheet.Cell(4, 2).Value = "Synthetic";
        sheet.Cell(4, 3).Value = "Wave4";
        sheet.Cell(4, 4).Value = "1APIC-1";
        sheet.Cell(4, 5).Value = "1AC";
        using MemoryStream stream = new();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    private static ImportStage W4ResourcesGuardStage(IReadOnlyDictionary<string, string?> metadata) => new(
        new ImportStageToken(Guid.NewGuid().ToString("N")),
        ImportKind.MassarStudents,
        "roster.xlsx",
        string.Empty,
        null,
        [new ImportRow(1, new Dictionary<string, string?> { ["code"] = "S1" })],
        new ImportReviewReport(ImportKind.MassarStudents, "roster.xlsx", 1, 1, [], [], true),
        new ImportContext(Year, "CODE-B", CycleCodes.Collegial, 1),
        DateTimeOffset.MaxValue,
        ImportStageStatus.Pending,
        metadata,
        ContextRevision: 0,
        TenantId: Guid.NewGuid());

    private static ServerRequestContext W4ResourcesRequestContext(string selectedYear) => new(
        new OpaqueSessionRecord(
            TokenHash: "W4-SESSION-HASH",
            UserId: 1,
            UserName: "directeur",
            Email: null,
            Role: "directeur",
            AllowedCycles: [CycleCodes.Collegial],
            LoginGeneration: 1,
            CreatedAtUtc: W4ResourcesFixedNow.AddHours(-1),
            AbsoluteExpiresAtUtc: W4ResourcesFixedNow.AddHours(12),
            SlidingExpiresAtUtc: W4ResourcesFixedNow.AddMinutes(30)),
        ActiveCycleCode: CycleCodes.Collegial,
        SelectedSchoolYear: selectedYear,
        OperationId: null);

    private static AcademicGradingSnapshot W4ResourcesSnapshot(string studentCode) => new(
        DocumentSchoolYear: Year,
        DataSchoolYear: Year,
        CycleCode: CycleCodes.Collegial,
        StudentCode: studentCode,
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
        StudentId: 100,
        IsProvisional: false);

    private static CalculationIssuanceRecord W4ResourcesRecord(AcademicGradingSnapshot snapshot)
    {
        (string json, string hash) = AcademicGradingSnapshot.SerializeAndHash(snapshot);
        return new CalculationIssuanceRecord
        {
            IssuanceKey = $"ISS-W4-{Guid.NewGuid():N}",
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
            ActorUserId = "1",
            ActorName = "directeur",
            PreparedAt = W4ResourcesFixedNow.UtcDateTime,
        };
    }

    private static byte[] W4ResourcesLegacyDraftKey(Guid deployment, Guid institution, long userId, DraftTarget target)
    {
        byte[] master = new byte[32];
        Array.Fill(master, (byte)0x2A);
        return HMACSHA256.HashData(master, JsonSerializer.SerializeToUtf8Bytes(
            new { purpose = "nibras-draft-v1", deployment, institution, user = userId, target }));
    }

    /// <summary>Yields one chunk, then simulates a full storage device mid-write.</summary>
    private sealed class W4ResourcesFailingStream : Stream
    {
        private bool _yielded;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (!_yielded)
            {
                _yielded = true;
                byte[] bytes = Encoding.UTF8.GetBytes("partial");
                Array.Copy(bytes, 0, buffer, offset, bytes.Length);
                return bytes.Length;
            }
            throw new IOException("Synthetic storage full.");
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!_yielded)
            {
                _yielded = true;
                byte[] bytes = Encoding.UTF8.GetBytes("partial");
                bytes.AsSpan().CopyTo(buffer.Span);
                return ValueTask.FromResult(bytes.Length);
            }
            throw new IOException("Synthetic storage full.");
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
