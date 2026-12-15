using System.Security.Cryptography;
using Pencil2.Application.Auth;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.SettingsMin;
using Pencil2.Contracts;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Tenancy.Resources;

namespace Pencil2.Server.ImportCenter;

/// <summary>
/// Authenticated caller for a Massar roster import preview. Values come from the
/// server session, never from the preview request body.
/// </summary>
public sealed record MassarRosterPreviewCaller(
    long ActorUserId,
    string SessionTokenHash,
    string CycleCode,
    string SchoolYear);

/// <summary>A Massar roster import preview, or a refusal that did not stage one.</summary>
public sealed record MassarRosterPreviewWork(
    MassarRosterStagedPreviewResponse? Preview,
    MassarRosterPreviewRefusal? Refusal);

/// <summary>Client-visible refusal for a Massar roster import preview.</summary>
public sealed record MassarRosterPreviewRefusal(int StatusCode, string ErrorCode, string Message);

/// <summary>
/// Builds a server-owned Massar roster import preview from a staged upload.
/// Parsing, validation, and stage ownership stay on the existing import pipeline.
/// The pipeline registered here has no committers, and the materialized workbook
/// is removed after the preview is staged in memory.
/// </summary>
public sealed class MassarRosterStagedPreviewService
{
    public const string TargetKind = "massar-roster";

    public const int MaxDiagnosticItems = 100;

    private const int StreamBufferSize = 81920;
    private const int MaxDetailLength = 400;

    private readonly IServerStagedUploadStore _uploads;
    private readonly ImportPipeline _pipeline;
    private readonly IActorProvider _actor;
    private readonly TenantFileLayout? _tenantFiles;
    private readonly TenantOperationScope? _tenantScope;
    private readonly ISchoolIdentityStore? _schoolIdentityStore;
    private readonly ImportStageStore? _stageStore;
    private readonly TenantImportDestinationGuard? _tenantDestinationGuard;

    public MassarRosterStagedPreviewService(
        IServerStagedUploadStore uploads,
        ImportPipeline pipeline,
        IActorProvider actor,
        TenantFileLayout? tenantFiles = null,
        TenantOperationScope? tenantScope = null,
        ISchoolIdentityStore? schoolIdentityStore = null,
        ImportStageStore? stageStore = null,
        TenantImportDestinationGuard? tenantDestinationGuard = null)
    {
        ArgumentNullException.ThrowIfNull(uploads);
        ArgumentNullException.ThrowIfNull(pipeline);
        ArgumentNullException.ThrowIfNull(actor);
        if ((tenantFiles is null) != (tenantScope is null))
        {
            throw new ArgumentException(
                "Tenant file layout and tenant operation scope must be supplied together.",
                nameof(tenantFiles));
        }

        if (pipeline.Committers.Count != 0)
        {
            throw new ArgumentException(
                "Massar roster staged preview does not commit imports.",
                nameof(pipeline));
        }

        _uploads = uploads;
        _pipeline = pipeline;
        _actor = actor;
        _tenantFiles = tenantFiles;
        _tenantScope = tenantScope;
        _schoolIdentityStore = schoolIdentityStore;
        _stageStore = stageStore;
        _tenantDestinationGuard = tenantDestinationGuard;
    }

    public static string PreviewRootDirectory { get; } =
        Path.Combine(Path.GetTempPath(), "pencil2-massar-roster-preview");

    public async Task<MassarRosterPreviewWork> PreviewAsync(
        MassarRosterPreviewCaller caller,
        MassarRosterStagedPreviewRequest? request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        EnsureActor(caller);
        MassarRosterPreviewRefusal? refused = Authorize(caller, request);
        if (refused is not null)
        {
            return new MassarRosterPreviewWork(null, refused);
        }

        string uploadId = request!.UploadId.Trim();
        string workspaceRoot = ResolveWorkspaceRoot();
        string workspace = CreateWorkspace(workspaceRoot);
        try
        {
            string workbookPath;
            await using (StagedUploadClaim claim = await _uploads.OpenVerifiedClaimAsync(
                    uploadId,
                    caller.ActorUserId,
                    caller.SessionTokenHash.Trim(),
                    caller.CycleCode.Trim(),
                    caller.SchoolYear.Trim(),
                    TargetKind,
                    ct).ConfigureAwait(false))
            {
                workbookPath = await MaterializeAsync(claim, workspace, ct).ConfigureAwait(false);
            }

            // In multi-school hosting the destination identity comes from the current
            // tenant's own school identity, never from request values.
            string institutionCode = request.InstitutionCode?.Trim() ?? string.Empty;
            string institutionName = request.InstitutionName?.Trim() ?? string.Empty;
            string? destinationCode = null;
            string? destinationName = null;
            SchoolIdentity? tenantIdentity = null;
            if (_tenantScope is not null && _schoolIdentityStore is not null)
            {
                tenantIdentity = await _schoolIdentityStore.GetAsync(ct).ConfigureAwait(false);
                destinationCode = _tenantScope.RequireCurrent().RegisteredSchoolCode
                    ?? (string.IsNullOrWhiteSpace(tenantIdentity.SchoolCode) ? null : tenantIdentity.SchoolCode.Trim());
                string normalizedTenantName = SchoolIdentity.NormalizeDocumentSchoolName(tenantIdentity.SchoolName);
                destinationName = string.IsNullOrEmpty(normalizedTenantName) ? null : normalizedTenantName;
                institutionCode = destinationCode ?? string.Empty;
                institutionName = destinationName ?? string.Empty;
            }

            ImportContext context = new(
                caller.SchoolYear.Trim(),
                institutionCode,
                caller.CycleCode.Trim(),
                caller.ActorUserId,
                InstitutionName: institutionName);

            ImportPreview preview = await _pipeline.PreviewAsync(
                ImportKind.MassarStudents,
                workbookPath,
                context,
                ct).ConfigureAwait(false);

            string? destinationStatus = null;
            bool? isProvisional = null;
            SchoolNameSuggestionDto? schoolNameSuggestion = null;
            if (_tenantDestinationGuard is not null
                && _tenantScope is not null
                && _stageStore is not null
                && preview.Failure is null
                && preview.Review is not null
                && preview.Token is not null)
            {
                ImportStage? staged = _stageStore.Peek(preview.Token);
                if (staged is not null)
                {
                    TenantImportDestinationDecision decision =
                        await _tenantDestinationGuard.EvaluateAsync(staged, ct).ConfigureAwait(false);
                    destinationStatus = decision.Status.ToString();
                    destinationCode = decision.DestinationInstitutionCode ?? destinationCode;
                    destinationName = decision.DestinationInstitutionName ?? destinationName;
                    isProvisional = tenantIdentity?.IsSchoolNameProvisional == true ? true : null;
                    schoolNameSuggestion = ServerImportCenterService.BuildSchoolNameSuggestion(
                        decision,
                        tenantIdentity,
                        _actor.Current);
                }
            }

            return Map(
                uploadId,
                caller,
                preview,
                destinationCode,
                destinationName,
                destinationStatus,
                isProvisional,
                schoolNameSuggestion);
        }
        finally
        {
            DeleteWorkspace(workspace, workspaceRoot);
        }
    }

    private void EnsureActor(MassarRosterPreviewCaller caller)
    {
        if (caller.ActorUserId <= 0 || string.IsNullOrWhiteSpace(caller.SessionTokenHash))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.AuthRequired, "Authentication is required.");
        }

        if (string.IsNullOrWhiteSpace(caller.CycleCode))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.CycleRequired, "An active education cycle is required.");
        }

        ActorContext actor = _actor.Current;
        if (actor.UserId <= 0)
        {
            throw new AuthorizationException(AuthorizationErrorCodes.AuthRequired, "Authentication is required.");
        }

        if (actor.UserId != caller.ActorUserId)
        {
            throw new AuthorizationException(AuthorizationErrorCodes.Forbidden, string.Empty);
        }

        AccessPolicy.Require(actor, Capability.ImportWrite);
        string cycle = AccessPolicy.RequireCycle(actor);
        if (!string.Equals(cycle, caller.CycleCode.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.Forbidden, string.Empty);
        }
    }

    private static MassarRosterPreviewRefusal? Authorize(
        MassarRosterPreviewCaller caller,
        MassarRosterStagedPreviewRequest? request)
    {
        if (request is null)
        {
            return Refusal(StatusCodes.Status400BadRequest, "INVALID_INPUT", "Request body is required.");
        }

        if (caller.ActorUserId <= 0 || string.IsNullOrWhiteSpace(caller.SessionTokenHash))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.AuthRequired, "Authentication is required.");
        }

        if (string.IsNullOrWhiteSpace(caller.CycleCode))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.CycleRequired, "An active education cycle is required.");
        }

        if (string.IsNullOrWhiteSpace(caller.SchoolYear))
        {
            return Refusal(StatusCodes.Status400BadRequest, "SCHOOL_YEAR_REQUIRED", "SchoolYear is required.");
        }

        if (string.IsNullOrWhiteSpace(request.UploadId))
        {
            return Refusal(StatusCodes.Status400BadRequest, "UPLOAD_ID_REQUIRED", "UploadId is required.");
        }

        string? confirmedYear = Normalize(request.SchoolYear);
        if (confirmedYear is not null
            && !string.Equals(confirmedYear, caller.SchoolYear.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return Refusal(
                StatusCodes.Status400BadRequest,
                "SCHOOL_YEAR_MISMATCH",
                "The request school year does not match the authorized school year.");
        }

        string? confirmedCycle = Normalize(request.CycleCode);
        if (confirmedCycle is not null
            && !string.Equals(confirmedCycle, caller.CycleCode.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return Refusal(
                StatusCodes.Status400BadRequest,
                "CYCLE_MISMATCH",
                "The request education cycle does not match the authorized education cycle.");
        }

        return null;
    }

    private string ResolveWorkspaceRoot() =>
        _tenantScope is null
            ? PreviewRootDirectory
            : _tenantFiles!.ImportPreviewsDirectory(_tenantScope.RequireCurrent().TenantId);

    private static MassarRosterPreviewWork Map(
        string uploadId,
        MassarRosterPreviewCaller caller,
        ImportPreview preview,
        string? destinationSchoolCode = null,
        string? destinationSchoolName = null,
        string? destinationStatus = null,
        bool? isDestinationSchoolNameProvisional = null,
        SchoolNameSuggestionDto? schoolNameSuggestion = null)
    {
        if (preview.Failure is not null || preview.Review is null || preview.Token is null)
        {
            ImportFailure failure = preview.Failure ?? new ImportFailure(
                ImportErrorCodes.Unknown,
                ImportSaveState.NoneSaved,
                null,
                []);
            string message = failure.Details.Count == 0
                ? failure.Code
                : string.Join(" ", failure.Details.Select(BoundDetail));
            return new MassarRosterPreviewWork(
                null,
                Refusal(StatusCodes.Status422UnprocessableEntity, failure.Code, message));
        }

        ImportReviewReport review = preview.Review;
        (IReadOnlyList<MassarRosterPreviewIssue> rejects, bool rejectsTruncated) =
            TakeIssues(review.Rejects);
        (IReadOnlyList<MassarRosterPreviewIssue> warnings, bool warningsTruncated) =
            TakeIssues(review.Warnings);

        StudentRosterCoverage? coverage = review.StudentCoverage;
        StudentRosterScopeSummary? scope = review.StudentRosterScope;
        MassarRosterExcludedCycle[] excluded = scope is null
            ? []
            : scope.ExcludedCycles
                .Select(cycle => new MassarRosterExcludedCycle(cycle.CycleCode, cycle.RowCount, cycle.SectionCount))
                .ToArray();

        MassarRosterStagedPreviewResponse response = new(
            MassarRosterStagedPreviewResponse.PreviewOutcome,
            uploadId,
            review.FileName,
            preview.SourceSha256?.ToLowerInvariant(),
            caller.CycleCode.Trim(),
            caller.SchoolYear.Trim(),
            TargetKind,
            preview.Token.Id,
            review.TotalRows,
            review.ValidRows,
            review.Rejects.Count,
            review.Warnings.Count,
            rejectsTruncated,
            warningsTruncated,
            rejects,
            warnings,
            new MassarRosterPreviewScope(
                coverage?.FileCodes.Count ?? 0,
                coverage?.CoveredSections.ToArray() ?? [],
                excluded))
        {
            DestinationSchoolCode = destinationSchoolCode,
            DestinationSchoolName = destinationSchoolName,
            DestinationStatus = destinationStatus,
            IsDestinationSchoolNameProvisional = isDestinationSchoolNameProvisional,
            SchoolNameSuggestion = schoolNameSuggestion,
        };

        return new MassarRosterPreviewWork(response, null);
    }

    private static (IReadOnlyList<MassarRosterPreviewIssue> Issues, bool Truncated) TakeIssues(
        IReadOnlyList<RowReject> source)
    {
        bool truncated = source.Count > MaxDiagnosticItems;
        MassarRosterPreviewIssue[] issues = source
            .Take(MaxDiagnosticItems)
            .Select(issue => new MassarRosterPreviewIssue(issue.RowNumber, issue.Code, BoundDetail(issue.Detail)))
            .ToArray();
        return (issues, truncated);
    }

    private static async Task<string> MaterializeAsync(
        StagedUploadClaim claim,
        string workspace,
        CancellationToken ct)
    {
        string workbookPath = Path.Combine(workspace, SanitizeFileName(claim.OriginalFileName));
        using IncrementalHash hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        FileStreamOptions streamOptions = new()
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            BufferSize = StreamBufferSize,
            Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
        };
        if (!OperatingSystem.IsWindows())
        {
            streamOptions.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        await using (FileStream output = new(workbookPath, streamOptions))
        {
            byte[] buffer = new byte[StreamBufferSize];
            while (true)
            {
                int read = await claim.Content.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                hasher.AppendData(buffer.AsSpan(0, read));
                await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            }

            await output.FlushAsync(ct).ConfigureAwait(false);
        }

        string actualHash = Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
        if (!string.Equals(actualHash, claim.ContentSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new StagedUploadAccessException(
                StatusCodes.Status403Forbidden,
                StagedUploadAccessException.IntegrityMismatchErrorCode,
                "The staged upload bytes do not match the recorded digest.");
        }

        return workbookPath;
    }

    private static string CreateWorkspace(string rootDirectory)
    {
        string workspace = Path.Combine(rootDirectory, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        return workspace;
    }

    private static void DeleteWorkspace(string workspace, string rootDirectory)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                if (Directory.Exists(workspace))
                {
                    Directory.Delete(workspace, recursive: true);
                }

                if (Directory.Exists(rootDirectory)
                    && !Directory.EnumerateFileSystemEntries(rootDirectory).Any())
                {
                    Directory.Delete(rootDirectory, recursive: false);
                }

                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // An invalid workbook can leave a reader handle for finalization.
                // The preview result is already decided; retry once finalizers run.
                if (attempt == 2)
                {
                    return;
                }

                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
        }
    }

    private static string SanitizeFileName(string originalFileName)
    {
        string name = Path.GetFileName(originalFileName.Trim());
        if (string.IsNullOrWhiteSpace(name) || name is "." or "..")
        {
            return "roster.xlsx";
        }

        foreach (char invalid in Path.GetInvalidFileNameChars())
        {
            name = name.Replace(invalid, '_');
        }

        return name.Length <= 120 ? name : name[..120];
    }

    private static string? BoundDetail(string? detail)
    {
        if (string.IsNullOrEmpty(detail) || detail.Length <= MaxDetailLength)
        {
            return detail;
        }

        return detail[..MaxDetailLength];
    }

    private static string? Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static MassarRosterPreviewRefusal Refusal(int statusCode, string errorCode, string message) =>
        new(statusCode, errorCode, message);
}
