using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Primitives;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class PilotMassarRosterPreviewClientTests
{
    private const string SessionToken = "session-token-massar-preview";
    private const string SchoolYear = "2025/2026";
    private const string AppVersion = "0.1.0";
    private const string FileName = "massar-roster.xlsx";
    private const string UploadId = "upload-massar-42";
    private const string StageToken = "stage-token-7";

    private static readonly byte[] RosterBytes = "synthetic-massar-roster"u8.ToArray();

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static readonly Uri PilotBaseAddress = new("https://pilot.example.test/");

    [Fact]
    public async Task StagedMassarRosterUploadReturnsTypedImportPreviewWithMatchingScopeHeaders()
    {
        PilotMassarRosterPreviewScope scope = Scope();
        using RecordingHandler handler = new(call =>
        {
            if (call.Uri.AbsolutePath == "/api/v1/imports/stage")
            {
                return Json(new ImportStagedUploadResponse(
                    UploadId,
                    FileName,
                    "synthetic-sha256",
                    call.Body.Length,
                    scope.CycleCode,
                    scope.SchoolYear,
                    PilotMassarRosterPreviewClient.TargetKind,
                    new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero)));
            }

            if (call.Uri.AbsolutePath == "/api/v1/imports/massar-roster/preview")
            {
                return Json(PreviewResponse(scope));
            }

            throw new InvalidOperationException($"Unexpected request {call.Method} {call.Uri.PathAndQuery}");
        });
        using HttpClient http = new(handler, disposeHandler: false) { BaseAddress = PilotBaseAddress };
        PilotMassarRosterPreviewClient client = new(http);

        using MemoryStream content = new(RosterBytes, writable: false);
        MassarRosterStagedPreviewResponse preview = await client.PreviewAsync(content, FileName, scope);

        Assert.Equal(2, handler.Calls.Count);
        RecordedCall stage = handler.Calls[0];
        RecordedCall previewCall = handler.Calls[1];
        Assert.Equal(HttpMethod.Post, stage.Method);
        Assert.Equal("/api/v1/imports/stage", stage.Uri.AbsolutePath);
        Dictionary<string, StringValues> stageQuery = QueryHelpers.ParseQuery(stage.Uri.Query);
        Assert.Equal(PilotMassarRosterPreviewClient.TargetKind, stageQuery["targetKind"].ToString());
        Assert.Equal(FileName, stageQuery["fileName"].ToString());
        Assert.Equal("application/octet-stream", stage.MediaType);
        Assert.Equal(RosterBytes, stage.Body);
        Assert.True(content.CanRead);

        Assert.Equal(HttpMethod.Post, previewCall.Method);
        Assert.Equal("/api/v1/imports/massar-roster/preview", previewCall.Uri.AbsolutePath);
        MassarRosterStagedPreviewRequest? previewRequest =
            JsonSerializer.Deserialize<MassarRosterStagedPreviewRequest>(previewCall.Body, JsonOptions);
        Assert.NotNull(previewRequest);
        Assert.Equal(UploadId, previewRequest.UploadId);
        Assert.Equal(scope.InstitutionName, previewRequest.InstitutionName);
        Assert.All(handler.Calls, call => AssertScopeHeaders(call, scope));
        Assert.Equal(UploadId, preview.UploadId);
        Assert.Equal(2, preview.AcceptedRows);
        Assert.True(preview.RejectsTruncated);
        MassarRosterPreviewIssue reject = Assert.Single(preview.Rejects);
        Assert.Equal("STUDENT_NAME_MISSING", reject.Code);
    }

    [Fact]
    public async Task RejectedStageDoesNotRequestImportPreview()
    {
        PilotMassarRosterPreviewScope scope = Scope();
        using RecordingHandler handler = new(_ =>
        {
            ApiErrorResponse error = new(
                "FILE_REQUIRED",
                "A readable request body stream is required.",
                "Validation",
                "trace-stage-1");
            return new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = JsonContent.Create(error, options: JsonOptions),
            };
        });
        using HttpClient http = new(handler, disposeHandler: false) { BaseAddress = PilotBaseAddress };
        PilotMassarRosterPreviewClient client = new(http);

        using MemoryStream content = new(RosterBytes, writable: false);
        Pencil2ApiException ex = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            client.PreviewAsync(content, FileName, scope));

        Assert.Equal(HttpStatusCode.BadRequest, ex.StatusCode);
        Assert.Equal("FILE_REQUIRED", ex.ErrorCode);
        Assert.Equal("A readable request body stream is required.", ex.Message);
        Assert.Equal("Validation", ex.FailureKind);
        Assert.Equal("trace-stage-1", ex.TraceId);

        RecordedCall stage = Assert.Single(handler.Calls);
        Assert.Equal(HttpMethod.Post, stage.Method);
        Assert.Equal("/api/v1/imports/stage", stage.Uri.AbsolutePath);
    }

    private static PilotMassarRosterPreviewScope Scope() =>
        new(
            SessionToken: SessionToken,
            CycleCode: CycleCodes.Collegial,
            SchoolYear: SchoolYear,
            AppVersion: AppVersion)
        {
            InstitutionName = "Test School",
        };

    private static MassarRosterStagedPreviewResponse PreviewResponse(PilotMassarRosterPreviewScope scope) =>
        new(
            MassarRosterStagedPreviewResponse.PreviewOutcome,
            UploadId,
            FileName,
            "synthetic-sha256",
            scope.CycleCode,
            scope.SchoolYear,
            PilotMassarRosterPreviewClient.TargetKind,
            StageToken,
            TotalRows: 3,
            AcceptedRows: 2,
            RejectedRows: 1,
            WarningCount: 1,
            RejectsTruncated: true,
            WarningsTruncated: true,
            Rejects: [new MassarRosterPreviewIssue(4, "STUDENT_NAME_MISSING", "missing name")],
            Warnings: [new MassarRosterPreviewIssue(5, "SECTION_UNMAPPED", null)],
            Scope: new MassarRosterPreviewScope(
                FileCodeCount: 2,
                CoveredSections: ["1AC-1"],
                ExcludedCycles: [new MassarRosterExcludedCycle(CycleCodes.Qualifiant, RowCount: 1, SectionCount: 1)]));

    private static void AssertScopeHeaders(RecordedCall call, PilotMassarRosterPreviewScope scope)
    {
        Assert.Equal(scope.SessionToken, call.Headers[Pencil2HttpHeaders.SessionToken]);
        Assert.Equal(scope.CycleCode, call.Headers[Pencil2HttpHeaders.CycleCode]);
        Assert.Equal(scope.SchoolYear, call.Headers[Pencil2HttpHeaders.SchoolYear]);
        Assert.Equal(scope.AppVersion, call.Headers[Pencil2HttpHeaders.AppVersion]);
    }

    private static HttpResponseMessage Json<T>(T body) =>
        new(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(body, options: JsonOptions),
        };

    private sealed record RecordedCall(
        HttpMethod Method,
        Uri Uri,
        IReadOnlyDictionary<string, string> Headers,
        byte[] Body,
        string? MediaType);

    private sealed class RecordingHandler(Func<RecordedCall, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<RecordedCall> Calls { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            byte[] body = request.Content is null
                ? []
                : await request.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            Dictionary<string, string> headers = new(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, IEnumerable<string>> header in request.Headers)
            {
                headers[header.Key] = string.Join(',', header.Value);
            }

            RecordedCall call = new(
                request.Method,
                request.RequestUri ?? throw new InvalidOperationException("Request URI is required."),
                headers,
                body,
                request.Content?.Headers.ContentType?.MediaType);
            Calls.Add(call);
            return respond(call);
        }
    }
}
