using System.Globalization;
using System.Net;
using Pencil2.App.ImportCenter;
using Pencil2.App.Services;
using Pencil2.Application.ImportCenter;
using Pencil2.Contracts.Client;
using Xunit;

namespace Pencil2.App.Tests.ImportCenter;

/// <summary>
/// Finding 5 (shared transient retry classification and pending operation
/// identity) and finding 7 (the committed result is authoritative for
/// reports), at the coordinator/builder level. The view-model level replay
/// sequences live in <see cref="ImportCenterPilotModeTests"/>.
/// </summary>
public sealed class ImportReportAndRetryClassificationTests
{
    private static readonly RowReject PreviewReject = new(3, "INVALID_GRADE", "preview reject");
    private static readonly RowReject PersistenceReject = new(9, "CYCLE_MISMATCH", "persisted reject");
    private static readonly RowReject PreviewWarning = new(0, "STALE_FILE", "preview warning");

    private static ImportReviewReport ReviewWith(params RowReject[] rejects) => new(
        ImportKind.Grades,
        "notes.xlsx",
        TotalRows: 10,
        ValidRows: 8,
        Rejects: rejects,
        UnmappableCodes: [],
        CanCommit: true)
    {
        Warnings = [PreviewWarning],
    };

    private static ImportCommitResult ResultWith(
        int committed, int skipped, ImportSaveState saveState, params RowReject[] rejects) => new(
        ImportKind.Grades,
        "notes.xlsx",
        CommittedRows: committed,
        SkippedRows: skipped,
        Rejects: rejects,
        SaveState: saveState);

    [Theory]
    [InlineData("ar", "تم", "لم يؤكد")]
    [InlineData("fr", "importés", "confirmé")]
    public void LocalizedResultsIncludeSavedAndSkippedCounts(string culture, string saved, string uncertain)
    {
        var localizer = new ResxLocalizer { CurrentCulture = CultureInfo.GetCultureInfo(culture) };
        string message = ImportReportBuilder.CompletionMessage(
            ResultWith(17, 3, ImportSaveState.FullySaved), localizer);
        Assert.Contains(saved, message);
        Assert.Contains("17", message);
        Assert.Contains("3", message);
        Assert.Contains(uncertain, localizer.GetString("Import_OutcomeUncertain"));
    }

    [Fact]
    public void CleanPreviewFollowedByPersistenceRejectReportsActualRejects()
    {
        // StudentsCommitter shape: result rejects start from the preview
        // rejects and gain persistence-time rejects after a clean preview.
        ImportReportData? report = ImportReportBuilder.From(
            ReviewWith(),
            ResultWith(1, 2, ImportSaveState.PartiallySaved, PersistenceReject));

        Assert.NotNull(report);
        Assert.Equal([PersistenceReject], report!.Rejects);
        Assert.Equal([PreviewWarning], report.Warnings);
        Assert.Equal(1, report.CommittedRows);
        Assert.Equal(2, report.SkippedRows);
        Assert.True(report.HasRejects);

        string clipboard = report.ToClipboardText([]);
        Assert.Contains("الصفوف المرفوضة: 1", clipboard);
        Assert.Contains("الصفوف المحفوظة: 1", clipboard);
        Assert.Contains("الصفوف المتخطاة: 2", clipboard);
        Assert.Contains("CYCLE_MISMATCH", clipboard);
    }

    [Fact]
    public void PreviewRejectsCarriedIntoResultAreNotCountedTwice()
    {
        ImportReportData? report = ImportReportBuilder.From(
            ReviewWith(PreviewReject),
            ResultWith(1, 1, ImportSaveState.PartiallySaved, PreviewReject, PersistenceReject));

        Assert.NotNull(report);
        Assert.Equal([PreviewReject, PersistenceReject], report!.Rejects);

        string csv = report.ToCsv(static key => key);
        Assert.Equal(1, CountOccurrences(csv, "INVALID_GRADE"));
        Assert.Equal(1, CountOccurrences(csv, "CYCLE_MISMATCH"));
        // The retained preview warning is exported once, separately.
        Assert.Equal(1, CountOccurrences(csv, "STALE_FILE"));
    }

    [Fact]
    public void CommitDropsPreviewRejectionsThatNoLongerApply()
    {
        ImportReportData? report = ImportReportBuilder.From(
            ReviewWith(PreviewReject),
            ResultWith(1, 1, ImportSaveState.PartiallySaved, PersistenceReject));

        Assert.NotNull(report);
        Assert.Equal([PersistenceReject], report!.Rejects);
        Assert.DoesNotContain(PreviewReject.Code, report.ToCsv(static key => key));
        Assert.DoesNotContain(PreviewReject.Code, report.ToClipboardText([]));
    }

    [Fact]
    public void WithoutCommitReportUsesPreviewRejectsAndHasNoCommittedCounts()
    {
        ImportReportData? report = ImportReportBuilder.From(ReviewWith(PreviewReject), result: null);

        Assert.NotNull(report);
        Assert.Equal([PreviewReject], report!.Rejects);
        Assert.Null(report.CommittedRows);
        Assert.Null(report.SkippedRows);
        Assert.DoesNotContain("الصفوف المحفوظة", report.ToClipboardText([]));
    }

    [Fact]
    public void ZeroSavedResultKeepsActualRejects()
    {
        ImportReportData? report = ImportReportBuilder.From(
            ReviewWith(),
            ResultWith(0, 0, ImportSaveState.NoneSaved, PersistenceReject));

        Assert.NotNull(report);
        Assert.True(report!.HasRejects);
        Assert.Equal(0, report.CommittedRows);
        Assert.Equal([PersistenceReject], report.Rejects);
    }

    [Fact]
    public void FullySavedWithoutRejectsHasNoRejectsButRetainsWarnings()
    {
        ImportReportData? report = ImportReportBuilder.From(
            ReviewWith(PreviewReject),
            ResultWith(10, 0, ImportSaveState.FullySaved));

        Assert.NotNull(report);
        Assert.False(report!.HasRejects);
        Assert.Empty(report.Rejects);
        Assert.Equal([PreviewWarning], report.Warnings);
    }

    [Fact]
    public void NoReviewAndNoResultReturnsNullReport() =>
        Assert.Null(ImportReportBuilder.From(review: null, result: null));

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, "", PilotOperationFailureKind.Retryable)]
    [InlineData(HttpStatusCode.BadGateway, "", PilotOperationFailureKind.Retryable)]
    [InlineData(HttpStatusCode.RequestTimeout, "", PilotOperationFailureKind.Retryable)]
    [InlineData(HttpStatusCode.Conflict, "OPERATION_IN_FLIGHT", PilotOperationFailureKind.Retryable)]
    [InlineData(HttpStatusCode.Conflict, "OPERATION_ID_PAYLOAD_MISMATCH", PilotOperationFailureKind.PayloadMismatch)]
    [InlineData(HttpStatusCode.BadRequest, "DB_BUSY", PilotOperationFailureKind.Retryable)]
    [InlineData(HttpStatusCode.BadRequest, "VALIDATION_FAILED", PilotOperationFailureKind.Permanent)]
    [InlineData(HttpStatusCode.Unauthorized, "", PilotOperationFailureKind.Permanent)]
    [InlineData(HttpStatusCode.UnprocessableEntity, "", PilotOperationFailureKind.Permanent)]
    public void RunnerClassifiesApiFailuresConsistently(
        HttpStatusCode statusCode, string errorCode, PilotOperationFailureKind expected)
    {
        var exception = new Pencil2ApiException(statusCode, errorCode, "failure");

        Assert.Equal(expected, PilotIdempotentOperationRunner.ClassifyApiException(exception));
    }

    [Fact]
    public void CoordinatorRetainsIdentityAcrossTimeoutAndInFlightUntilDefinitiveOutcome()
    {
        var coordinator = new PilotImportCommitCoordinator();
        string operationId = coordinator.GetOrCreateOperationId("fingerprint-1");

        Assert.Equal(
            PilotCommitFailureDisposition.RetainedUncertain,
            coordinator.ApplyException(new HttpRequestException("timeout")));
        Assert.True(coordinator.IsOutcomeUncertain);
        Assert.Equal(operationId, coordinator.GetOrCreateOperationId("fingerprint-1"));

        Assert.Equal(
            PilotCommitFailureDisposition.RetainedUncertain,
            coordinator.ApplyException(new Pencil2ApiException(
                HttpStatusCode.Conflict, "OPERATION_IN_FLIGHT", "running")));
        Assert.Equal(operationId, coordinator.PendingOperationId);
        Assert.Equal(operationId, coordinator.GetOrCreateOperationId("fingerprint-1"));

        coordinator.MarkDefinitiveOutcome();
        Assert.False(coordinator.HasPendingOperation);
        Assert.False(coordinator.IsOutcomeUncertain);
        Assert.NotEqual(operationId, coordinator.GetOrCreateOperationId("fingerprint-1"));
    }

    [Fact]
    public void CoordinatorRotatesIdentityWhenFingerprintChanges()
    {
        var coordinator = new PilotImportCommitCoordinator();
        string first = coordinator.GetOrCreateOperationId("stage-a");
        coordinator.ApplyException(new HttpRequestException("timeout"));
        Assert.True(coordinator.IsOutcomeUncertain);

        string rotated = coordinator.GetOrCreateOperationId("stage-b");

        Assert.NotEqual(first, rotated);
        Assert.False(coordinator.IsOutcomeUncertain);
        Assert.Equal(rotated, coordinator.GetOrCreateOperationId("stage-b"));
    }

    [Fact]
    public void CoordinatorClearsIdentityOnPayloadMismatchAndPermanentFailure()
    {
        var mismatch = new PilotImportCommitCoordinator();
        mismatch.GetOrCreateOperationId("fingerprint");
        Assert.Equal(
            PilotCommitFailureDisposition.ClearedPayloadMismatch,
            mismatch.ApplyException(new Pencil2ApiException(
                HttpStatusCode.Conflict, "OPERATION_ID_PAYLOAD_MISMATCH", "mismatch")));
        Assert.False(mismatch.HasPendingOperation);
        Assert.False(mismatch.IsOutcomeUncertain);

        var permanent = new PilotImportCommitCoordinator();
        permanent.GetOrCreateOperationId("fingerprint");
        Assert.Equal(
            PilotCommitFailureDisposition.ClearedDefinitive,
            permanent.ApplyException(new Pencil2ApiException(
                HttpStatusCode.UnprocessableEntity, "VALIDATION_FAILED", "invalid")));
        Assert.False(permanent.HasPendingOperation);
    }

    [Fact]
    public void CoordinatorRetainsIdentityForCallerCancellationAndUndecidedOutcomes()
    {
        var cancelled = new PilotImportCommitCoordinator();
        string operationId = cancelled.GetOrCreateOperationId("fingerprint");
        Assert.Equal(
            PilotCommitFailureDisposition.RetainedUncertain,
            cancelled.ApplyException(new OperationCanceledException()));
        Assert.Equal(operationId, cancelled.PendingOperationId);

        var undecided = new PilotImportCommitCoordinator();
        string undecidedId = undecided.GetOrCreateOperationId("fingerprint");
        Assert.Equal(
            PilotCommitFailureDisposition.RetainedUncertain,
            undecided.ApplyFailureOutcome(outcomeConfirmed: false));
        Assert.True(undecided.IsOutcomeUncertain);
        Assert.Equal(undecidedId, undecided.GetOrCreateOperationId("fingerprint"));

        Assert.Equal(
            PilotCommitFailureDisposition.ClearedDefinitive,
            undecided.ApplyFailureOutcome(outcomeConfirmed: true));
        Assert.False(undecided.HasPendingOperation);
        Assert.False(undecided.IsOutcomeUncertain);
    }

    private static int CountOccurrences(string text, string value)
    {
        int count = 0;
        int index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }
}
