using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Pencil2.App.DirectorLicensing;
using Pencil2.App.Services;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Infrastructure.ImportCenter.SchoolProfiles;
using Xunit;

namespace Pencil2.App.Tests;

/// <summary>
/// Arabic Windows trial-work migration (synthetic data only, stubbed transport):
/// discovery of the director's trial workspace after sign-in and before school entry,
/// preview with exact counts and per-conflict review, explicit "keep existing"
/// confirmation (never a silent skip), same-operation-id retry after an unknown
/// commit result, and clearing of all merge state on account change. Also pins the
/// signup hint that an e-mail contact receives the verification code by e-mail while
/// non-e-mail contacts keep their existing delivery channel.
/// </summary>
[Trait("Category", "DirectorLicense")]
public sealed class DirectorLicenseMergeWindowTests
{
    private static readonly Uri ServerUri = new("https://staging.example.test/");
    private static readonly Guid AssignmentId = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid TenantId = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly Guid WorkspaceId = Guid.Parse("77777777-7777-7777-7777-777777777777");
    private static readonly Guid OtherWorkspaceId = Guid.Parse("78787878-7878-7878-7878-787878787878");
    private static readonly Guid PreviewId1 = Guid.Parse("99999999-9999-9999-9999-999999999999");
    private static readonly Guid PreviewId2 = Guid.Parse("90909090-9090-9090-9090-909090909090");
    private const string SchoolCode = "SCH-001";
    private const long LocalUserId = 42;

    private static ServerPilotOptions PilotOptions() => new(Enabled: true);

    private static HttpResponseMessage JsonResponse(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static string D(Guid id) => id.ToString("D");

    private static SessionInfoDto MeInfo() =>
        new(LocalUserId, "directeur.test", "directeur@example.test", "directeur", false, ["c3"], "2026-2027", 7)
        {
            School = new SchoolSessionIdentity(TenantId, SchoolCode, 3),
        };

    private static DirectorAssignmentOpenResponse OpenResponse() =>
        new()
        {
            Token = "school-token",
            ExpiresAtUtc = new DateTimeOffset(2026, 12, 16, 8, 0, 0, TimeSpan.Zero),
            TenantId = TenantId,
            SchoolCode = SchoolCode,
            AssignmentId = AssignmentId,
            AssignmentVersion = 2,
            AccessGeneration = 3,
            LocalUserId = LocalUserId,
            ConfigVersion = 7,
        };

    private static DirectorTrialMergePreviewResponse DefaultPreview(Guid? previewId = null) =>
        new()
        {
            PreviewId = previewId ?? PreviewId1,
            WorkspaceId = WorkspaceId,
            TenantId = TenantId,
            DestinationKind = DirectorTrialMergeKinds.NewGeneration,
            TrialRevision = 4,
            AssignmentVersion = 2,
            DestinationVersion = 7,
            ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(10),
            SourceEntryCount = 5,
            DestinationEntryCount = 4,
            InsertableCount = 2,
            AlreadyPresentCount = 1,
            ConflictCount = 2,
            Conflicts =
            [
                new DirectorTrialMergeConflict
                {
                    Scope = "students",
                    NaturalKey = "STU-1",
                    Kind = DirectorTrialMergeKinds.ContentMismatch,
                    SourcePayloadHash = new string('a', 64),
                    DestinationPayloadHash = new string('b', 64),
                },
                new DirectorTrialMergeConflict
                {
                    Scope = "grades",
                    NaturalKey = "GRD-9",
                    Kind = DirectorTrialMergeKinds.ScopeMismatch,
                    SourcePayloadHash = new string('c', 64),
                    DestinationPayloadHash = null,
                },
            ],
            Fingerprint = "preview-fingerprint",
        };

    // ---------- HTTP wire contract ----------

    [Fact]
    public async Task DiscoveryUsesDirectorBearerOnlyAndParsesWorkspaceShape()
    {
        var handler = new RecordingHandlerMerge(_ => JsonResponse(HttpStatusCode.OK,
            $"{{\"workspaceId\":\"{D(WorkspaceId)}\",\"tenantId\":\"{D(TenantId)}\",\"status\":\"TrialActive\",\"revision\":4}}"));
        var client = new DirectorLicensingHttpClient(PilotOptions(), _ => new HttpClient(handler) { BaseAddress = ServerUri });

        DirectorTrialWorkspaceDiscoveryResponse discovered = await client.GetTrialWorkspaceAsync(ServerUri, "director-token");

        Assert.Equal(WorkspaceId, discovered.WorkspaceId);
        Assert.Equal(TenantId, discovered.TenantId);
        Assert.Equal("TrialActive", discovered.Status);
        Assert.Equal(4, discovered.Revision);
        RecordedRequestMerge request = Assert.Single(handler.Requests);
        Assert.Equal("https://staging.example.test/api/v1/director/trial-workspace", request.Uri.ToString());
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("Bearer director-token", request.Authorization);
        Assert.Null(request.SchoolCodeHeader);
        Assert.Null(request.SessionTokenHeader);
    }

    [Fact]
    public async Task Discovery404SurfacesMachineCodeForNoTrialWorkspace()
    {
        var handler = new RecordingHandlerMerge(_ => JsonResponse(
            HttpStatusCode.NotFound, "{\"code\":\"trial_not_found\"}"));
        var client = new DirectorLicensingHttpClient(PilotOptions(), _ => new HttpClient(handler) { BaseAddress = ServerUri });

        Pencil2ApiException ex = await Assert.ThrowsAsync<Pencil2ApiException>(
            () => client.GetTrialWorkspaceAsync(ServerUri, "director-token"));

        Assert.Equal(HttpStatusCode.NotFound, ex.StatusCode);
        Assert.Equal("trial_not_found", ex.ErrorCode);
    }

    [Fact]
    public async Task PreviewSendsDestinationAndParsesExactCountsAndConflicts()
    {
        string json = $"{{\"previewId\":\"{D(PreviewId1)}\",\"workspaceId\":\"{D(WorkspaceId)}\",\"tenantId\":\"{D(TenantId)}\","
            + "\"destinationKind\":\"NewGeneration\",\"trialRevision\":4,\"assignmentVersion\":2,\"destinationVersion\":7,"
            + "\"expiresAt\":\"2026-12-15T09:00:00Z\",\"sourceEntryCount\":5,\"destinationEntryCount\":4,"
            + "\"insertableCount\":2,\"alreadyPresentCount\":1,\"conflictCount\":2,"
            + "\"conflicts\":[{\"scope\":\"students\",\"naturalKey\":\"STU-1\",\"kind\":\"ContentMismatch\","
            + "\"sourcePayloadHash\":\"aaa\",\"destinationPayloadHash\":\"bbb\"},"
            + "{\"scope\":\"grades\",\"naturalKey\":\"GRD-9\",\"kind\":\"ScopeMismatch\","
            + "\"sourcePayloadHash\":\"ccc\",\"destinationPayloadHash\":null}],\"fingerprint\":\"fp-1\"}";
        var handler = new RecordingHandlerMerge(_ => JsonResponse(HttpStatusCode.OK, json));
        var client = new DirectorLicensingHttpClient(PilotOptions(), _ => new HttpClient(handler) { BaseAddress = ServerUri });

        DirectorTrialMergePreviewResponse preview = await client.PreviewTrialMergeAsync(
            ServerUri, "director-token", WorkspaceId, TenantId);

        Assert.Equal(PreviewId1, preview.PreviewId);
        Assert.Equal(5, preview.SourceEntryCount);
        Assert.Equal(4, preview.DestinationEntryCount);
        Assert.Equal(2, preview.InsertableCount);
        Assert.Equal(1, preview.AlreadyPresentCount);
        Assert.Equal(2, preview.ConflictCount);
        Assert.Equal(2, preview.Conflicts.Count);
        Assert.Equal("students", preview.Conflicts[0].Scope);
        Assert.Equal("STU-1", preview.Conflicts[0].NaturalKey);
        Assert.Equal(DirectorTrialMergeKinds.ContentMismatch, preview.Conflicts[0].Kind);
        Assert.Equal("bbb", preview.Conflicts[0].DestinationPayloadHash);
        Assert.Null(preview.Conflicts[1].DestinationPayloadHash);
        RecordedRequestMerge request = Assert.Single(handler.Requests);
        Assert.Equal($"https://staging.example.test/api/v1/director/trial-workspaces/{D(WorkspaceId)}/merge-preview", request.Uri.ToString());
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("Bearer director-token", request.Authorization);
        Assert.Null(request.SchoolCodeHeader);
        using JsonDocument body = JsonDocument.Parse(request.Body!);
        Assert.Equal(D(TenantId), body.RootElement.GetProperty("destinationTenantId").GetString());
    }

    [Fact]
    public async Task CommitSendsPreviewOperationAndSkipResolutionsVerbatim()
    {
        Guid operationId = Guid.Parse("12121212-1212-1212-1212-121212121212");
        var handler = new RecordingHandlerMerge(_ => JsonResponse(HttpStatusCode.OK,
            $"{{\"operationId\":\"{D(operationId)}\",\"previewId\":\"{D(PreviewId1)}\",\"status\":\"Succeeded\","
            + "\"insertedCount\":2,\"skippedExistingCount\":1,\"skippedConflictCount\":2,"
            + "\"destinationVersionAfter\":9,\"completedAt\":\"2026-12-15T09:05:00Z\"}"));
        var client = new DirectorLicensingHttpClient(PilotOptions(), _ => new HttpClient(handler) { BaseAddress = ServerUri });
        var request = new DirectorTrialMergeCommitRequest(
            PreviewId1,
            operationId,
            [
                new DirectorTrialMergeResolutionRequest("students", "STU-1", DirectorTrialMergeResolutionChoices.Skip),
                new DirectorTrialMergeResolutionRequest("grades", "GRD-9", DirectorTrialMergeResolutionChoices.Skip),
            ]);

        DirectorTrialMergeCommitResponse committed = await client.CommitTrialMergeAsync(
            ServerUri, "director-token", WorkspaceId, request);

        Assert.Equal(operationId, committed.OperationId);
        Assert.Equal("Succeeded", committed.Status);
        Assert.Equal(2, committed.InsertedCount);
        Assert.Equal(1, committed.SkippedExistingCount);
        Assert.Equal(2, committed.SkippedConflictCount);
        Assert.Equal(9, committed.DestinationVersionAfter);
        RecordedRequestMerge sent = Assert.Single(handler.Requests);
        Assert.Equal($"https://staging.example.test/api/v1/director/trial-workspaces/{D(WorkspaceId)}/merge-commit", sent.Uri.ToString());
        Assert.Equal("Bearer director-token", sent.Authorization);
        Assert.Null(sent.SchoolCodeHeader);
        using JsonDocument body = JsonDocument.Parse(sent.Body!);
        Assert.Equal(D(PreviewId1), body.RootElement.GetProperty("previewId").GetString());
        Assert.Equal(D(operationId), body.RootElement.GetProperty("operationId").GetString());
        JsonElement resolutions = body.RootElement.GetProperty("resolutions");
        Assert.Equal(2, resolutions.GetArrayLength());
        Assert.Equal("students", resolutions[0].GetProperty("scope").GetString());
        Assert.Equal("STU-1", resolutions[0].GetProperty("naturalKey").GetString());
        Assert.Equal("Skip", resolutions[0].GetProperty("choice").GetString());
        Assert.Equal("grades", resolutions[1].GetProperty("scope").GetString());
        Assert.Equal("Skip", resolutions[1].GetProperty("choice").GetString());
    }

    // ---------- view-model journey ----------

    private sealed class FakeMergeClient : IDirectorLicensingClient
    {
        public bool Capabilities { get; set; } = true;

        public Queue<string> LoginTokens { get; } = new(["director-token-a"]);

        public DirectorTrialWorkspaceDiscoveryResponse DiscoveryResult { get; set; } = new()
        {
            WorkspaceId = WorkspaceId,
            TenantId = TenantId,
            Status = "TrialActive",
            Revision = 4,
        };

        public Pencil2ApiException? DiscoveryException { get; set; }

        public List<string> DiscoveryTokens { get; } = [];

        public List<(string FullName, string Contact, string Password)> RegisterCalls { get; } = [];

        public Pencil2ApiException? PreviewException { get; set; }

        public Guid? NextPreviewId { get; set; }

        public List<(string Token, Guid WorkspaceId, Guid? DestinationTenantId)> PreviewCalls { get; } = [];

        public Func<DirectorTrialMergeCommitRequest, DirectorTrialMergeCommitResponse>? CommitHandler { get; set; }

        public List<DirectorTrialMergeCommitRequest> CommitRequests { get; } = [];

        public List<Guid> OpenCalls { get; } = [];

        public string? RevokedToken { get; private set; }

        public Task LogoutAsync(Uri serverUri, string directorToken, CancellationToken ct = default)
        {
            RevokedToken = directorToken;
            return Task.CompletedTask;
        }

        public Task<DirectorCapabilitiesResponse> GetCapabilitiesAsync(Uri serverUri, CancellationToken ct = default) =>
            Task.FromResult(new DirectorCapabilitiesResponse { DirectorLicensing = Capabilities });

        public Task<DirectorAccountAcknowledgement> RegisterAccountAsync(
            Uri serverUri, string fullName, string contact, string password, CancellationToken ct = default)
        {
            RegisterCalls.Add((fullName, contact, password));
            return Task.FromResult(new DirectorAccountAcknowledgement { Status = "Pending" });
        }

        public Task<DirectorAccountAcknowledgement> VerifyContactAsync(
            Uri serverUri, string contact, string code, CancellationToken ct = default) =>
            Task.FromResult(new DirectorAccountAcknowledgement { Verified = true, Status = "Active" });

        public Task<DirectorLoginResponse> LoginAsync(
            Uri serverUri, string contact, string password, CancellationToken ct = default) =>
            Task.FromResult(new DirectorLoginResponse
            {
                Token = LoginTokens.Count > 0 ? LoginTokens.Dequeue() : "director-token-z",
            });

        public Task<DirectorSchoolRequestCreatedResponse> CreateSchoolRequestAsync(
            Uri serverUri, string directorToken, DirectorSchoolRequestCreateRequest request, CancellationToken ct = default) =>
            Task.FromResult(new DirectorSchoolRequestCreatedResponse { Status = "Pending" });

        public Task<DirectorSubscriptionRequestCreatedResponse> CreateSubscriptionRequestAsync(
            Uri serverUri, string directorToken, string kind, string idempotencyKey, CancellationToken ct = default) =>
            Task.FromResult(new DirectorSubscriptionRequestCreatedResponse { Status = "Pending" });

        public Task<DirectorSubscriptionListResponse> ListSubscriptionRequestsAsync(
            Uri serverUri, string directorToken, CancellationToken ct = default) =>
            Task.FromResult(new DirectorSubscriptionListResponse());

        public Task<DirectorTrialWorkspaceDiscoveryResponse> GetTrialWorkspaceAsync(
            Uri serverUri, string directorToken, CancellationToken ct = default)
        {
            DiscoveryTokens.Add(directorToken);
            return DiscoveryException is not null
                ? Task.FromException<DirectorTrialWorkspaceDiscoveryResponse>(DiscoveryException)
                : Task.FromResult(DiscoveryResult);
        }

        internal Guid? ResumeId { get; set; }

        public Task<DirectorTrialMergePreviewResponse> PreviewTrialMergeAsync(
            Uri serverUri, string directorToken, Guid workspaceId, Guid? destinationTenantId, CancellationToken ct = default)
        {
            PreviewCalls.Add((directorToken, workspaceId, destinationTenantId));
            if (PreviewException is not null)
            {
                return Task.FromException<DirectorTrialMergePreviewResponse>(PreviewException);
            }

            DirectorTrialMergePreviewResponse preview = DefaultPreview(NextPreviewId) with { ResumeOperationId = ResumeId };
            return Task.FromResult(preview with { WorkspaceId = workspaceId });
        }

        public Task<DirectorTrialMergeCommitResponse> CommitTrialMergeAsync(
            Uri serverUri, string directorToken, Guid workspaceId, DirectorTrialMergeCommitRequest request, CancellationToken ct = default)
        {
            DirectorTrialMergeCommitRequest snapshot = new(
                request.PreviewId, request.OperationId, request.Resolutions.ToArray());
            CommitRequests.Add(snapshot);
            if (CommitHandler is not null)
            {
                return Task.FromResult(CommitHandler(snapshot));
            }

            return Task.FromResult(DefaultCommit(snapshot));
        }

        public Task<DirectorAssignmentOpenResponse> OpenAssignmentAsync(
            Uri serverUri, string directorToken, Guid assignmentId, string? officeBindingHeader = null, CancellationToken ct = default)
        {
            OpenCalls.Add(assignmentId);
            return Task.FromResult(OpenResponse());
        }

        public Task<SessionInfoDto> GetSchoolSessionInfoAsync(
            Uri serverUri, string schoolSessionToken, string schoolCode, string? officeBindingHeader = null, CancellationToken ct = default) =>
            Task.FromResult(MeInfo());
    }

    private static DirectorTrialMergeCommitResponse DefaultCommit(DirectorTrialMergeCommitRequest request) =>
        new()
        {
            OperationId = request.OperationId,
            PreviewId = request.PreviewId,
            Status = DirectorTrialMergeKinds.Succeeded,
            InsertedCount = 2,
            SkippedExistingCount = 1,
            SkippedConflictCount = request.Resolutions.Count,
            DestinationVersionAfter = 9,
            CompletedAt = DateTimeOffset.UtcNow,
        };

    private sealed class FakeMergeInspector : IDirectorSchoolIdentityFileInspector
    {
        public Task<SchoolIdentityFileProposal> InspectAsync(string path, CancellationToken ct = default) =>
            Task.FromException<SchoolIdentityFileProposal>(new InvalidDataException("unused"));
    }

    private static DirectorLicensingViewModel NewViewModel(FakeMergeClient client) =>
        new(new RecordingErrorSink(), client, new FakeMergeInspector(), serverUri: ServerUri);

    private static async Task<DirectorLicensingViewModel> SignedInAsync(FakeMergeClient client)
    {
        DirectorLicensingViewModel viewModel = NewViewModel(client);
        viewModel.Contact = "director@example.test";
        Assert.True(await viewModel.ProbeCapabilitiesAsync());
        Assert.True(await viewModel.DirectorLoginAsync("correct-password"));
        Assert.True(viewModel.IsSignedIn);
        return viewModel;
    }

    private static void KeepEveryConflict(DirectorLicensingViewModel viewModel)
    {
        foreach (DirectorTrialMergeConflictReviewItem item in viewModel.TrialMergeConflicts)
        {
            item.KeepExisting = true;
        }
    }

    [Fact]
    public async Task LoginDiscoversTrialWorkspaceBeforeSchoolEntry()
    {
        var client = new FakeMergeClient();
        using DirectorLicensingViewModel viewModel = await SignedInAsync(client);

        Assert.Equal(["director-token-a"], client.DiscoveryTokens);
        Assert.True(viewModel.HasDiscoveredTrialWorkspace);
        Assert.True(viewModel.HasTrialMergeOffer);
        Assert.Equal(WorkspaceId, viewModel.DiscoveredTrialWorkspaceId);
        Assert.Equal(D(WorkspaceId), viewModel.TrialWorkspaceIdText);
        Assert.Contains("عمل تجريبي بانتظار النقل", viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.Contains("قبل فتح المؤسسة", viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LoginWithoutTrialWorkspaceLeavesSchoolEntryOpen()
    {
        var client = new FakeMergeClient
        {
            DiscoveryException = new Pencil2ApiException(
                HttpStatusCode.NotFound, "trial_not_found", "none"),
        };
        using DirectorLicensingViewModel viewModel = await SignedInAsync(client);

        Assert.False(viewModel.HasDiscoveredTrialWorkspace);
        Assert.False(viewModel.HasTrialMergeOffer);

        viewModel.AssignmentIdText = D(AssignmentId);
        DirectorAssignmentSchoolSessionReady? ready = null;
        viewModel.AssignmentSchoolSessionReady += handoff => ready = handoff;
        Assert.True(await viewModel.OpenAssignmentIntoPilotAsync());
        Assert.Equal([AssignmentId], client.OpenCalls);
        Assert.NotNull(ready);
    }

    [Fact]
    public async Task ManualDiscovery404ReportsNoTrialWorkspace()
    {
        var client = new FakeMergeClient();
        using DirectorLicensingViewModel viewModel = await SignedInAsync(client);
        Assert.True(viewModel.HasTrialMergeOffer);

        client.DiscoveryException = new Pencil2ApiException(
            HttpStatusCode.NotFound, "trial_not_found", "none");
        Assert.False(await viewModel.DiscoverTrialWorkspaceAsync());
        Assert.False(viewModel.HasTrialMergeOffer);
        Assert.Contains("لا توجد مساحة تجربة", viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PreviewShowsExactCountsAndUndecidedConflicts()
    {
        var client = new FakeMergeClient();
        using DirectorLicensingViewModel viewModel = await SignedInAsync(client);

        Assert.True(await viewModel.PreviewTrialMergeAsync());

        (string token, Guid workspaceId, Guid? destination) = Assert.Single(client.PreviewCalls);
        Assert.Equal("director-token-a", token);
        Assert.Equal(WorkspaceId, workspaceId);
        Assert.Equal(TenantId, destination);
        Assert.True(viewModel.HasTrialMergePreview);
        Assert.Equal(PreviewId1, viewModel.TrialMergePreviewId);
        Assert.Contains("سجلات التجربة: 5", viewModel.TrialMergeSummaryLine, StringComparison.Ordinal);
        Assert.Contains("الوجهة الحالية: 4", viewModel.TrialMergeSummaryLine, StringComparison.Ordinal);
        Assert.Contains("سيُنسخ: 2", viewModel.TrialMergeSummaryLine, StringComparison.Ordinal);
        Assert.Contains("موجود أصلًا: 1", viewModel.TrialMergeSummaryLine, StringComparison.Ordinal);
        Assert.Contains("تعارضات: 2", viewModel.TrialMergeSummaryLine, StringComparison.Ordinal);
        Assert.Equal(2, viewModel.TrialMergeConflicts.Count);
        Assert.All(viewModel.TrialMergeConflicts, item => Assert.False(item.KeepExisting));
        Assert.Equal("STU-1", viewModel.TrialMergeConflicts[0].NaturalKey);
        Assert.False(viewModel.IsTrialMergeConflictsResolved);
        Assert.False(viewModel.CanCommitTrialMerge);
    }

    [Fact]
    public async Task CommitWithoutExplicitPerConflictOrOverallConfirmationSendsNothing()
    {
        var client = new FakeMergeClient();
        using DirectorLicensingViewModel viewModel = await SignedInAsync(client);
        Assert.True(await viewModel.PreviewTrialMergeAsync());

        // Only one of two conflicts explicitly kept: nothing may be sent.
        viewModel.TrialMergeConflicts[0].KeepExisting = true;
        viewModel.TrialMergeConfirmed = true;
        Assert.False(await viewModel.CommitTrialMergeAsync());
        Assert.Empty(client.CommitRequests);
        Assert.Contains("لم تُراجَع بعد تعارضات", viewModel.ErrorMessage, StringComparison.Ordinal);

        // Every conflict kept but no overall confirmation: still nothing sent.
        viewModel.TrialMergeConflicts[1].KeepExisting = true;
        viewModel.TrialMergeConfirmed = false;
        Assert.False(viewModel.IsTrialMergeConflictsResolved is false);
        Assert.False(await viewModel.CommitTrialMergeAsync());
        Assert.Empty(client.CommitRequests);
        Assert.Contains("أكّد صراحةً", viewModel.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReopenedClientReviewsAndResumesTheOriginalOperation()
    {
        Guid operation = Guid.NewGuid();
        var client = new FakeMergeClient { ResumeId = operation };
        using DirectorLicensingViewModel viewModel = await SignedInAsync(client);
        Assert.True(await viewModel.PreviewTrialMergeAsync());
        Assert.True(viewModel.TrialMergeCommitOutcomeUnknown);
        Assert.False(viewModel.CanCommitTrialMerge);
        KeepEveryConflict(viewModel);
        viewModel.TrialMergeConfirmed = true;
        Assert.True(await viewModel.CommitTrialMergeAsync());
        Assert.Equal(operation, Assert.Single(client.CommitRequests).OperationId);
    }

    [Fact]
    public async Task CommitWithEveryConflictExplicitlyKeptCopiesAndClearsPreview()
    {
        var client = new FakeMergeClient();
        using DirectorLicensingViewModel viewModel = await SignedInAsync(client);
        Assert.True(await viewModel.PreviewTrialMergeAsync());
        KeepEveryConflict(viewModel);
        viewModel.TrialMergeConfirmed = true;
        Assert.True(viewModel.CanCommitTrialMerge);

        Assert.True(await viewModel.CommitTrialMergeAsync());

        DirectorTrialMergeCommitRequest sent = Assert.Single(client.CommitRequests);
        Assert.Equal(PreviewId1, sent.PreviewId);
        Assert.NotEqual(Guid.Empty, sent.OperationId);
        Assert.Equal(2, sent.Resolutions.Count);
        Assert.All(sent.Resolutions, r => Assert.Equal(DirectorTrialMergeResolutionChoices.Skip, r.Choice));
        Assert.Equal("STU-1", sent.Resolutions[0].NaturalKey);
        Assert.Equal("GRD-9", sent.Resolutions[1].NaturalKey);
        Assert.False(viewModel.HasTrialMergePreview);
        Assert.Empty(viewModel.TrialMergeConflicts);
        Assert.Null(viewModel.TrialMergePendingOperationId);
        Assert.False(viewModel.HasTrialMergeOffer);
        Assert.Contains("نُسخ: 2", viewModel.TrialMergeSummaryLine, StringComparison.Ordinal);
        Assert.Contains("عند التعارض: 2", viewModel.TrialMergeSummaryLine, StringComparison.Ordinal);
        Assert.Contains("تم نقل عمل التجربة بنجاح", viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnknownCommitResultRetriesWithTheSameOperationId()
    {
        var client = new FakeMergeClient();
        using DirectorLicensingViewModel viewModel = await SignedInAsync(client);
        Assert.True(await viewModel.PreviewTrialMergeAsync());
        KeepEveryConflict(viewModel);
        viewModel.TrialMergeConfirmed = true;

        int attempts = 0;
        client.CommitHandler = request =>
        {
            attempts++;
            return attempts == 1
                ? throw new HttpRequestException("response lost")
                : DefaultCommit(request);
        };

        Assert.False(await viewModel.CommitTrialMergeAsync());
        Assert.True(viewModel.HasTrialMergePreview);
        Assert.True(viewModel.TrialMergeCommitOutcomeUnknown);
        Assert.NotNull(viewModel.TrialMergePendingOperationId);
        Assert.Contains("رقم العملية نفسه", viewModel.ErrorMessage, StringComparison.Ordinal);

        Assert.True(await viewModel.CommitTrialMergeAsync());
        Assert.Equal(2, client.CommitRequests.Count);
        Assert.Equal(client.CommitRequests[0].OperationId, client.CommitRequests[1].OperationId);
        Assert.Equal(client.CommitRequests[0].PreviewId, client.CommitRequests[1].PreviewId);
        Assert.Equal(2, client.CommitRequests[1].Resolutions.Count);
        Assert.Null(viewModel.TrialMergePendingOperationId);
        Assert.False(viewModel.TrialMergeCommitOutcomeUnknown);
    }

    [Fact]
    public async Task CancelDiscardsReviewWithoutSendingAnything()
    {
        var client = new FakeMergeClient();
        using DirectorLicensingViewModel viewModel = await SignedInAsync(client);
        Assert.True(await viewModel.PreviewTrialMergeAsync());
        viewModel.TrialMergeConflicts[0].KeepExisting = true;
        viewModel.TrialMergeConfirmed = true;

        Assert.True(viewModel.CancelTrialMerge());

        Assert.False(viewModel.HasTrialMergePreview);
        Assert.Empty(viewModel.TrialMergeConflicts);
        Assert.Null(viewModel.TrialMergePendingOperationId);
        Assert.False(viewModel.CanCommitTrialMerge);
        Assert.Empty(client.CommitRequests);
        Assert.Contains("تم إلغاء نقل عمل التجربة", viewModel.StatusMessage, StringComparison.Ordinal);

        // The cancellation lifts the school-entry gate again.
        viewModel.AssignmentIdText = D(AssignmentId);
        Assert.True(await viewModel.OpenAssignmentIntoPilotAsync());
        Assert.Equal([AssignmentId], client.OpenCalls);
    }

    [Fact]
    public async Task LoadedPreviewBlocksSchoolEntryUntilCancelled()
    {
        var client = new FakeMergeClient();
        using DirectorLicensingViewModel viewModel = await SignedInAsync(client);
        Assert.True(await viewModel.PreviewTrialMergeAsync());
        viewModel.AssignmentIdText = D(AssignmentId);

        Assert.False(await viewModel.OpenAssignmentIntoPilotAsync());
        Assert.Empty(client.OpenCalls);
        Assert.Contains("أنهِ نقل عمل التجربة أو ألغِه", viewModel.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NewPreviewResetsChoicesAndPendingOperation()
    {
        var client = new FakeMergeClient();
        using DirectorLicensingViewModel viewModel = await SignedInAsync(client);
        Assert.True(await viewModel.PreviewTrialMergeAsync());
        KeepEveryConflict(viewModel);
        viewModel.TrialMergeConfirmed = true;
        client.CommitHandler = _ => throw new HttpRequestException("response lost");
        Assert.False(await viewModel.CommitTrialMergeAsync());
        Guid firstOperation = Assert.NotNull(viewModel.TrialMergePendingOperationId);

        client.CommitHandler = null;
        client.NextPreviewId = PreviewId2;
        Assert.True(await viewModel.PreviewTrialMergeAsync());

        Assert.Equal(PreviewId2, viewModel.TrialMergePreviewId);
        Assert.All(viewModel.TrialMergeConflicts, item => Assert.False(item.KeepExisting));
        Assert.False(viewModel.TrialMergeConfirmed);
        Assert.Null(viewModel.TrialMergePendingOperationId);

        KeepEveryConflict(viewModel);
        viewModel.TrialMergeConfirmed = true;
        Assert.True(await viewModel.CommitTrialMergeAsync());
        Assert.NotEqual(firstOperation, client.CommitRequests[^1].OperationId);
        Assert.Equal(PreviewId2, client.CommitRequests[^1].PreviewId);
    }

    [Fact]
    public async Task StalePreviewServerReplyClearsReviewAndAsksForRepreview()
    {
        var client = new FakeMergeClient();
        using DirectorLicensingViewModel viewModel = await SignedInAsync(client);
        Assert.True(await viewModel.PreviewTrialMergeAsync());
        KeepEveryConflict(viewModel);
        viewModel.TrialMergeConfirmed = true;
        client.CommitHandler = _ => throw new Pencil2ApiException(
            HttpStatusCode.Conflict, "preview_stale", "stale");

        Assert.False(await viewModel.CommitTrialMergeAsync());

        Assert.False(viewModel.HasTrialMergePreview);
        Assert.Empty(viewModel.TrialMergeConflicts);
        Assert.Null(viewModel.TrialMergePendingOperationId);
        Assert.Contains("عاين النقل من جديد", viewModel.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AccountChangeClearsSensitiveMergeState()
    {
        var client = new FakeMergeClient();
        using DirectorLicensingViewModel viewModel = await SignedInAsync(client);
        Assert.True(await viewModel.PreviewTrialMergeAsync());
        KeepEveryConflict(viewModel);
        viewModel.TrialMergeConfirmed = true;
        client.CommitHandler = _ => throw new HttpRequestException("response lost");
        Assert.False(await viewModel.CommitTrialMergeAsync());
        Assert.NotNull(viewModel.TrialMergePendingOperationId);

        Assert.True(await viewModel.SignOutAsync());
        Assert.Equal("director-token-a", client.RevokedToken);
        Assert.False(viewModel.HasTrialMergePreview);
        Assert.False(viewModel.HasTrialMergeOffer);
        Assert.Empty(viewModel.TrialMergeConflicts);
        Assert.Null(viewModel.TrialMergePendingOperationId);
        Assert.Equal(string.Empty, viewModel.TrialMergeDiscoveryLine);
        Assert.Equal(string.Empty, viewModel.TrialMergeSummaryLine);

        // A different director signs in: nothing from the previous account resurfaces.
        client.LoginTokens.Enqueue("director-token-b");
        client.DiscoveryResult = new DirectorTrialWorkspaceDiscoveryResponse
        {
            WorkspaceId = OtherWorkspaceId,
            TenantId = TenantId,
            Status = "TrialExpired",
            Revision = 7,
        };
        viewModel.Contact = "other-director@example.test";
        Assert.True(await viewModel.DirectorLoginAsync("correct-password"));

        Assert.Equal("director-token-b", client.DiscoveryTokens[^1]);
        Assert.Equal(OtherWorkspaceId, viewModel.DiscoveredTrialWorkspaceId);
        Assert.False(viewModel.HasTrialMergePreview);
        Assert.Empty(viewModel.TrialMergeConflicts);
        Assert.Null(viewModel.TrialMergePendingOperationId);
    }

    [Fact]
    public async Task UnauthorizedPreviewClearsSessionAndMergeState()
    {
        var client = new FakeMergeClient();
        using DirectorLicensingViewModel viewModel = await SignedInAsync(client);
        client.PreviewException = new Pencil2ApiException(
            HttpStatusCode.Unauthorized, "UNAUTHENTICATED", "session ended");

        Assert.False(await viewModel.PreviewTrialMergeAsync());

        Assert.False(viewModel.IsSignedIn);
        Assert.False(viewModel.HasDirectorToken);
        Assert.False(viewModel.HasTrialMergeOffer);
        Assert.Empty(viewModel.TrialMergeConflicts);
    }

    [Fact]
    public async Task EmailContactGetsEmailDeliveryHintAndPhoneContactStillRegisters()
    {
        var client = new FakeMergeClient();
        using DirectorLicensingViewModel viewModel = NewViewModel(client);

        viewModel.Contact = "director@example.test";
        Assert.True(viewModel.IsEmailContact);
        Assert.Contains("عبر البريد الإلكتروني", viewModel.VerificationCodeDeliveryHint, StringComparison.Ordinal);

        // A non-e-mail contact is not gated or rewritten: it still registers as typed
        // and its code arrives through its own (non-e-mail) channel.
        viewModel.Contact = "+212612345678";
        Assert.False(viewModel.IsEmailContact);
        Assert.Contains("رقم الهاتف", viewModel.VerificationCodeDeliveryHint, StringComparison.Ordinal);
        viewModel.FullName = "مدير تجريبي";
        Assert.True(await viewModel.RegisterAsync("correct-password"));
        Assert.Equal("+212612345678", Assert.Single(client.RegisterCalls).Contact);

        viewModel.Contact = string.Empty;
        Assert.False(viewModel.IsEmailContact);
        Assert.Contains("بريدًا إلكترونيًا", viewModel.VerificationCodeDeliveryHint, StringComparison.Ordinal);
    }

    [Fact]
    public void LoginWindowExposesArabicMergeReviewAndEmailHint()
    {
        string xaml = File.ReadAllText(Path.Combine(
            SolutionPaths.Root, "src", "Pencil2.App", "Startup", "LoginWindow.xaml"));
        Assert.Contains("x:Name=\"LoginButton\"", xaml, StringComparison.Ordinal);
        Assert.Contains("Click=\"Login_Click\"", xaml, StringComparison.Ordinal);
        Assert.Contains("{Binding VerificationCodeDeliveryHint}", xaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"DirectorDiscoverTrialButton\"", xaml, StringComparison.Ordinal);
        Assert.Contains("Click=\"DirectorDiscoverTrial_Click\"", xaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"DirectorPreviewTrialMergeButton\"", xaml, StringComparison.Ordinal);
        Assert.Contains("Click=\"DirectorPreviewTrialMerge_Click\"", xaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"DirectorTrialMergeConflictList\"", xaml, StringComparison.Ordinal);
        Assert.Contains("ItemsSource=\"{Binding TrialMergeConflicts}\"", xaml, StringComparison.Ordinal);
        Assert.Contains("IsChecked=\"{Binding KeepExisting, Mode=TwoWay}\"", xaml, StringComparison.Ordinal);
        Assert.Contains("الاحتفاظ بالموجود", xaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"DirectorTrialMergeConfirmBox\"", xaml, StringComparison.Ordinal);
        Assert.Contains("IsChecked=\"{Binding TrialMergeConfirmed, Mode=TwoWay}\"", xaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"DirectorCommitTrialMergeButton\"", xaml, StringComparison.Ordinal);
        Assert.Contains("Click=\"DirectorCommitTrialMerge_Click\"", xaml, StringComparison.Ordinal);
        Assert.Contains("IsEnabled=\"{Binding CanCommitTrialMerge}\"", xaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"DirectorCancelTrialMergeButton\"", xaml, StringComparison.Ordinal);
        Assert.Contains("Click=\"DirectorCancelTrialMerge_Click\"", xaml, StringComparison.Ordinal);

        string codeBehind = File.ReadAllText(Path.Combine(
            SolutionPaths.Root, "src", "Pencil2.App", "Startup", "LoginWindow.xaml.cs"));
        Assert.Contains("DirectorDiscoverTrial_Click", codeBehind, StringComparison.Ordinal);
        Assert.Contains("DirectorPreviewTrialMerge_Click", codeBehind, StringComparison.Ordinal);
        Assert.Contains("DirectorCommitTrialMerge_Click", codeBehind, StringComparison.Ordinal);
        Assert.Contains("DirectorCancelTrialMerge_Click", codeBehind, StringComparison.Ordinal);
        Assert.DoesNotContain("DirectorCommitTrialMergeButton.IsEnabled =", codeBehind, StringComparison.Ordinal);
        Assert.Contains("DiscoverTrialWorkspaceCommand", codeBehind, StringComparison.Ordinal);
        Assert.Contains("PreviewTrialMergeCommand", codeBehind, StringComparison.Ordinal);
        Assert.Contains("CommitTrialMergeCommand", codeBehind, StringComparison.Ordinal);
        Assert.Contains("CancelTrialMergeCommand", codeBehind, StringComparison.Ordinal);
    }

    private sealed record RecordedRequestMerge(
        Uri Uri,
        HttpMethod Method,
        string? Body,
        string? Authorization,
        string? SchoolCodeHeader,
        string? SessionTokenHeader);

    private sealed class RecordingHandlerMerge(
        Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<RecordedRequestMerge> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string? body = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            Requests.Add(new RecordedRequestMerge(
                request.RequestUri!,
                request.Method,
                body,
                request.Headers.Authorization?.ToString(),
                Header(request, "X-School-Code"),
                Header(request, "X-Session-Token")));
            return respond(request);
        }

        private static string? Header(HttpRequestMessage request, string name) =>
            request.Headers.TryGetValues(name, out IEnumerable<string>? values)
                ? string.Join(",", values)
                : null;
    }
}
