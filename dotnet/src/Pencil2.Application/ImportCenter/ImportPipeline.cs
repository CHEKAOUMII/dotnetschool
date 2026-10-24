// M11: import-center pipeline (parser -> validator -> commit). Spec:
// js/import-center/* (import-readers, import-type-check, import-preflight-policy,
// students/grades-import-parser, normalize) + settings-imports page. Flows:
// Massar students, PPR teachers, FET timetable, grades. Single transaction per
// batch; rejects are reported, never auto-fixed; idempotent re-run by legacy key.
using System.Globalization;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Domain.Common;

namespace Pencil2.Application.ImportCenter;

public enum ImportKind
{
    MassarStudents,
    PprTeachers,
    FetTimetable,
    Grades,
    Absences,
    StudentStatus,
    Orientation
}

/// <param name="ActorUserId">Acting user id recorded by the import audit sink.</param>
/// <param name="LastImportUtc">Time of the last successful import of this kind (stale-file preflight); null if none.</param>
public sealed record ImportContext(
    string SchoolYear,
    string InstitutionCode,
    string CycleCode,
    long ActorUserId,
    DateTime? LastImportUtc = null,
    string InstitutionName = "");

/// <summary>Result of a preview: the review plus the exact rows that were validated (reused by commit).</summary>
public sealed record ImportPreview(
    ImportReviewReport? Review,
    IReadOnlyList<ImportRow> Rows,
    ImportFailure? Failure);

public sealed record ImportRow(int RowNumber, IReadOnlyDictionary<string, string?> Values);

public sealed record RowReject(int RowNumber, string Code, string? Detail);

public sealed record ImportReviewReport(
    ImportKind Kind,
    string FileName,
    int TotalRows,
    int ValidRows,
    IReadOnlyList<RowReject> Rejects,
    IReadOnlyList<string> UnmappableCodes,
    bool CanCommit)
{
    /// <summary>Non-blocking preflight findings (e.g. STALE_FILE). Not rejected rows.</summary>
    public IReadOnlyList<RowReject> Warnings { get; init; } = Array.Empty<RowReject>();
}

public sealed record ImportCommitResult(
    ImportKind Kind,
    string FileName,
    int CommittedRows,
    int SkippedRows,
    IReadOnlyList<RowReject> Rejects,
    ImportSaveState SaveState);

public interface IImportReader
{
    bool CanRead(string fileName);

    /// <summary>Reads rows using the column template of <paramref name="kind"/>. Must not block the caller's thread.</summary>
    Task<IReadOnlyList<ImportRow>> ReadAsync(string path, ImportKind kind, CancellationToken ct = default);
}

public interface IImportValidator
{
    ImportKind Kind { get; }

    Task<ImportReviewReport> ValidateAsync(
        IReadOnlyList<ImportRow> rows,
        string fileName,
        ImportContext context,
        CancellationToken ct = default);
}

public interface IImportCommitter
{
    ImportKind Kind { get; }

    Task<ImportCommitResult> CommitAsync(
        IReadOnlyList<ImportRow> validRows,
        ImportReviewReport review,
        ImportContext context,
        CancellationToken ct = default);
}

/// <summary>
/// Orchestrates read -> preflight -> validate -> (review) -> commit.
/// Preflight checks (year/institution/cycle/template) fail closed before any read.
/// </summary>
public sealed class ImportPipeline
{
    private readonly IReadOnlyList<IImportReader> _readers;
    private readonly IReadOnlyList<IImportValidator> _validators;
    private readonly IReadOnlyList<IImportCommitter> _committers;
    private readonly IActorProvider _actor;
    private readonly Func<string, string>? _localize;
    private readonly IImportAuditSink? _auditSink;
    private readonly IUnitOfWork? _unitOfWork;
    private readonly Func<Exception, string>? _logFailure;

    public ImportPipeline(
        IEnumerable<IImportReader> readers,
        IEnumerable<IImportValidator> validators,
        IEnumerable<IImportCommitter> committers,
        IActorProvider actor,
        Func<string, string>? localize = null,
        IImportAuditSink? auditSink = null,
        IUnitOfWork? unitOfWork = null,
        Func<Exception, string>? logFailure = null)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (auditSink is not null && unitOfWork is null)
        {
            throw new ArgumentException(
                "An import audit sink requires a unit of work so the audit row commits or rolls back with the import.",
                nameof(unitOfWork));
        }

        _readers = readers.ToList();
        _validators = validators.ToList();
        _committers = committers.ToList();
        _actor = actor;
        _localize = localize;
        _auditSink = auditSink;
        _unitOfWork = unitOfWork;
        _logFailure = logFailure;
    }

    public IReadOnlyList<IImportReader> Readers => _readers;
    public IReadOnlyList<IImportValidator> Validators => _validators;
    public IReadOnlyList<IImportCommitter> Committers => _committers;

    public static string DestinationUnavailableReasonCode(ImportContext context)
    {
        bool yearMissing = string.IsNullOrWhiteSpace(context.SchoolYear);
        bool cycleMissing = string.IsNullOrWhiteSpace(context.CycleCode);

        if (yearMissing && cycleMissing)
        {
            return ImportErrorCodes.DestinationContextUnavailable;
        }

        if (yearMissing)
        {
            return ImportErrorCodes.DestinationYearMissing;
        }

        if (cycleMissing)
        {
            return ImportErrorCodes.DestinationCycleMissing;
        }

        return string.Empty;
    }

    public static string DestinationUnavailableMessageKey(ImportContext context)
    {
        string code = DestinationUnavailableReasonCode(context);
        return string.IsNullOrEmpty(code) ? string.Empty : ImportErrorCodes.MessageKey(code);
    }

    public static IReadOnlyList<string> DestinationUnavailableDetails(ImportContext context, Func<string, string>? localize = null)
    {
        string key = DestinationUnavailableMessageKey(context);
        if (string.IsNullOrEmpty(key))
        {
            return Array.Empty<string>();
        }

        if (localize is not null)
        {
            string localized = localize(key);
            if (!string.IsNullOrEmpty(localized) && !localized.StartsWith('!'))
            {
                return [localized];
            }
        }

        return key switch
        {
            "Import_Error_DESTINATION_YEAR_MISSING" => ["تعذر التحقق من وجهة الحفظ الحالية (السنة الدراسية غير محددة)."],
            "Import_Error_DESTINATION_CYCLE_MISSING" => ["تعذر التحقق من وجهة الحفظ الحالية (السلك التعليمي غير محدد)."],
            _ => ["تعذر التحقق من وجهة الحفظ الحالية (السنة الدراسية والسلك التعليمي غير محددين)."]
        };
    }

    public async Task<(ImportReviewReport? Review, ImportFailure? Failure)> PreviewAsync(
        ImportKind kind,
        string path,
        ImportContext context,
        CancellationToken ct = default)
    {
        ImportPreview preview = await PreviewWithRowsAsync(kind, path, context, ct).ConfigureAwait(false);
        return (preview.Review, preview.Failure);
    }

    public async Task<ImportPreview> PreviewWithRowsAsync(
        ImportKind kind,
        string path,
        ImportContext context,
        CancellationToken ct = default)
    {
        ImportContext effectiveContext = BindContext(context);

        // Fail closed if destination context is unavailable
        if (string.IsNullOrWhiteSpace(effectiveContext.SchoolYear) || string.IsNullOrWhiteSpace(effectiveContext.CycleCode))
        {
            return Failed(new ImportFailure(
                ImportErrorCodes.DestinationContextUnavailable, ImportSaveState.NoneSaved,
                System.IO.Path.GetFileName(path), DestinationUnavailableDetails(effectiveContext, _localize)));
        }

        var reader = _readers.FirstOrDefault(r => r.CanRead(path));
        if (reader is null)
        {
            return Failed(new ImportFailure(
                ImportErrorCodes.InvalidFileStructure, ImportSaveState.NoneSaved,
                System.IO.Path.GetFileName(path), Array.Empty<string>()));
        }

        IReadOnlyList<ImportRow> rows;
        try
        {
            rows = await reader.ReadAsync(path, kind, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (IsExpectedFailure(ex))
        {
            return Failed(new ImportFailure(
                ImportErrorCodes.FileReadError, ImportSaveState.NoneSaved,
                System.IO.Path.GetFileName(path), FailureDetails(ex)));
        }

        if (rows.Count == 0)
        {
            return Failed(new ImportFailure(
                ImportErrorCodes.EmptyFile, ImportSaveState.NoneSaved,
                System.IO.Path.GetFileName(path), Array.Empty<string>()));
        }

        DateTime? fileMtime = null;
        try
        {
            if (System.IO.File.Exists(path))
            {
                fileMtime = System.IO.File.GetLastWriteTimeUtc(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // Ignore file system time errors
        }

        // Run preflight checks
        SheetMetadata? fileMetadata = null;
        if (rows.Count > 0)
        {
            var firstRow = rows[0];
            firstRow.Values.TryGetValue("school_name", out string? schoolName);
            firstRow.Values.TryGetValue("level", out string? level);
            firstRow.Values.TryGetValue("section", out string? section);
            firstRow.Values.TryGetValue("schoolYear", out string? schoolYear);
            fileMetadata = new SheetMetadata(schoolName ?? string.Empty, level ?? string.Empty, section ?? string.Empty, schoolYear ?? string.Empty);
        }

        var preflight = ImportPreflight.Evaluate(
            kind, path, effectiveContext, fileMetadata, rows, fileMtime, effectiveContext.LastImportUtc, _localize);
        if (preflight.IsBlocked)
        {
            return Failed(new ImportFailure(
                preflight.PrimaryErrorCode ?? ImportErrorCodes.Unknown,
                ImportSaveState.NoneSaved,
                System.IO.Path.GetFileName(path),
                preflight.BlockingChecks.Select(c => c.Message ?? c.Code ?? c.Key).ToList()));
        }

        var validator = _validators.FirstOrDefault(v => v.Kind == kind);
        if (validator is null)
        {
            return Failed(new ImportFailure(
                ImportErrorCodes.ImportUnavailable, ImportSaveState.NoneSaved,
                System.IO.Path.GetFileName(path), Array.Empty<string>()));
        }

        ImportReviewReport review;
        try
        {
            review = await validator.ValidateAsync(rows, System.IO.Path.GetFileName(path), effectiveContext, ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (IsExpectedFailure(ex))
        {
            // Fail closed: a validator that cannot reach its data must never produce a committable review.
            return Failed(new ImportFailure(
                ImportErrorCodes.StudentsUnavailable, ImportSaveState.NoneSaved,
                System.IO.Path.GetFileName(path), FailureDetails(ex)));
        }

        if (preflight.WarningChecks.Count > 0)
        {
            review = review with
            {
                Warnings = preflight.WarningChecks
                    .Select(w => new RowReject(-1, w.Code ?? w.Key, w.Message))
                    .ToList()
            };
        }

        return new ImportPreview(review, rows, null);
    }

    private static ImportPreview Failed(ImportFailure failure) =>
        new(null, Array.Empty<ImportRow>(), failure);

    /// <summary>
    /// D-RF11/Task 6: the session is the source of truth for cycle and actor id.
    /// A caller-supplied value may confirm it, never override it.
    /// </summary>
    private ImportContext BindContext(ImportContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        ActorContext actor = _actor.Current;
        string actorCycle = AccessPolicy.RequireCycle(actor);

        if (!string.IsNullOrWhiteSpace(context.CycleCode)
            && !string.Equals(context.CycleCode.Trim(), actorCycle, StringComparison.OrdinalIgnoreCase))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.Forbidden, string.Empty);
        }

        if (context.ActorUserId != 0 && context.ActorUserId != actor.UserId)
        {
            throw new AuthorizationException(AuthorizationErrorCodes.Forbidden, string.Empty);
        }

        return context with { CycleCode = actorCycle, ActorUserId = actor.UserId };
    }

    /// <summary>
    /// Boundaries catch only failures that already have a user-facing contract.
    /// Unexpected exceptions (including EF/SQLite types, which Application must
    /// not reference) propagate to the App error presenter.
    /// </summary>
    private static bool IsExpectedFailure(Exception exception) =>
        exception is UserFacingException
            or IOException
            or InvalidDataException
            or UnauthorizedAccessException;

    /// <summary>
    /// Logs the failure and returns the localized reference suffix for the UI.
    /// The exception text itself must never reach <see cref="ImportFailure.Details"/>.
    /// </summary>
    private string[] FailureDetails(Exception exception)
    {
        string? errorId = _logFailure?.Invoke(exception);
        if (string.IsNullOrWhiteSpace(errorId))
        {
            return Array.Empty<string>();
        }

        if (_localize is null)
        {
            return [errorId];
        }

        string template = _localize("Error.Reference");
        if (string.IsNullOrEmpty(template) || template.StartsWith('!'))
        {
            return [errorId];
        }

        return [string.Format(CultureInfo.CurrentCulture, template, errorId)];
    }

    private async Task<ImportCommitResult> CommitWithAuditAsync(
        IImportCommitter committer,
        IReadOnlyList<ImportRow> validRows,
        ImportReviewReport review,
        ImportContext context,
        CancellationToken ct)
    {
        if (_auditSink is null)
        {
            return await committer.CommitAsync(validRows, review, context, ct).ConfigureAwait(false);
        }

        // P2: the audit row and the imported rows share one transaction. If the
        // audit insert fails, the import rolls back instead of leaving a committed
        // run with no trail. The constructor rejects an audit sink without a unit.
        return await _unitOfWork!.ExecuteAsync(async token =>
        {
            ImportCommitResult result = await committer.CommitAsync(validRows, review, context, token)
                .ConfigureAwait(false);
            if (result.SaveState != ImportSaveState.NoneSaved)
            {
                await _auditSink.RecordCommittedAsync(result, context, token).ConfigureAwait(false);
            }

            return result;
        }, ct).ConfigureAwait(false);
    }

    public async Task<(ImportCommitResult? Result, ImportFailure? Failure)> CommitAsync(
        ImportKind kind,
        IReadOnlyList<ImportRow> validRows,
        ImportReviewReport review,
        ImportContext context,
        CancellationToken ct = default)
    {
        ImportContext effectiveContext = BindContext(context);

        if (!AccessPolicy.IsAllowed(_actor.Current, Capability.ImportWrite))
        {
            return (null, new ImportFailure(
                ImportErrorCodes.Forbidden, ImportSaveState.NoneSaved, review.FileName, Array.Empty<string>()));
        }

        if (!review.CanCommit)
        {
            return (null, new ImportFailure(
                (review.Rejects.Count > 0 ? review.Rejects[0].Code : null) ?? ImportErrorCodes.Unknown,
                ImportSaveState.NoneSaved, review.FileName,
                review.Rejects.Select(r => $"Row {r.RowNumber}: {r.Code}").ToList()));
        }

        var committer = _committers.FirstOrDefault(c => c.Kind == kind);
        if (committer is null)
        {
            return (null, new ImportFailure(
                ImportErrorCodes.ImportUnavailable, ImportSaveState.NoneSaved,
                review.FileName, Array.Empty<string>()));
        }

        try
        {
            ImportCommitResult result = await CommitWithAuditAsync(
                committer, validRows, review, effectiveContext, ct).ConfigureAwait(false);
            return (result, null);
        }
        catch (OperationCanceledException)
        {
            // H11: a cancelled commit is not a rollback; keep the caller's token observable.
            throw;
        }
        catch (Exception ex) when (IsExpectedFailure(ex))
        {
            return (null, new ImportFailure(
                ImportErrorCodes.ImportRollback, ImportSaveState.NoneSaved,
                review.FileName, FailureDetails(ex)));
        }
    }
}
