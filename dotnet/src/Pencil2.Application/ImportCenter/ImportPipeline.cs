// M11: import-center pipeline (parser -> validator -> commit). Spec:
// js/import-center/* (import-readers, import-type-check, import-preflight-policy,
// students/grades-import-parser, normalize) + settings-imports page. Flows:
// Massar students, PPR teachers, FET timetable, grades. Single transaction per
// batch; rejects are reported, never auto-fixed; idempotent re-run by legacy key.
using System.Globalization;
using System.Security.Cryptography;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Application.ImportCenter.Fet;
using Pencil2.Application.ImportCenter.NotesCc;
using Pencil2.Application.ImportCenter.Ppr;
using Pencil2.Domain.Common;
using Pencil2.Domain.Importing;

namespace Pencil2.Application.ImportCenter;

public enum ImportKind
{
    MassarStudents,
    PprTeachers,
    FetTimetable,
    Grades,
    Absences,
    StudentStatus,
    Orientation,
    StudentArrivals,
    StudentDepartures,
}

/// <param name="ActorUserId">Acting user id recorded by the import audit sink.</param>
/// <param name="LastImportUtc">Time of the last successful import of this kind (stale-file preflight); null if none.</param>
/// <param name="ChangesConfirmed">
/// True when the user explicitly confirmed changing stored marks (R8.4). Preview leaves it
/// false; only the commit call may set it.
/// </param>
public sealed record ImportContext(
    string SchoolYear,
    string InstitutionCode,
    string CycleCode,
    long ActorUserId,
    DateTime? LastImportUtc = null,
    string InstitutionName = "",
    bool ChangesConfirmed = false);

/// <summary>Result of a preview: typed review report and opaque server-side stage token (or failure).</summary>
public sealed record ImportPreview(
    ImportReviewReport? Review,
    ImportFailure? Failure,
    ImportStageToken? Token = null)
{
    public bool CanCommit => Review?.CanCommit == true && Failure is null;

    /// <summary>
    /// The source fingerprint used for the preview, including a preflight refusal
    /// based on the parsed workbook. An earlier identity probe can compare this value
    /// to determine whether its routing decisions still describe the workbook.
    /// </summary>
    public string? SourceSha256 { get; init; }
}

public sealed record ImportRow(int RowNumber, IReadOnlyDictionary<string, string?> Values);

/// <summary>
/// One rejected row or cell. <see cref="Field"/> is the assessment code for a
/// cell-scope reject and null for a row-scope reject (design §5.1, R7.1).
/// </summary>
public sealed record RowReject(int RowNumber, string Code, string? Detail)
{
    public string? Field { get; init; }
}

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

    /// <summary>Grade-specific review counts and changes (design §5.2).</summary>
    public GradeDiff? Diff { get; init; }

    public PprTeacherSummary? PprSummary { get; init; }

    /// <summary>FET teacher-resolution and timetable totals for preview.</summary>
    public FetTimetableSummary? FetSummary { get; init; }

    /// <summary>Absence-specific review counts and changes.</summary>
    public AbsenceDiff? AbsenceDiff { get; init; }

    public StudentRosterCoverage? StudentCoverage { get; init; }

    /// <summary>Destination-scope summary for a mixed Massar roster.</summary>
    public StudentRosterScopeSummary? StudentRosterScope { get; init; }

    /// <summary>
    /// Typed payload produced by the validator that built this review (for
    /// example the fresh roster destination scope). It is set only on a fresh
    /// validation result: the pipeline strips it from the staged preview copy,
    /// so a commit always re-derives it inside the commit transaction and never
    /// reuses preview-time database results.
    /// </summary>
    public IImportValidationPayload? ValidationPayload { get; init; }
}

/// <summary>
/// Marker for a kind-specific typed validation payload. Validators attach one
/// to <see cref="ImportReviewReport.ValidationPayload"/>; committers of the
/// same kind may use it during the transaction that produced the fresh review.
/// The payload may contain destination data read by that validation. Direct
/// committer callers must omit the payload if the validation ran outside that
/// transaction or covered a different selection of rows.
/// </summary>
public interface IImportValidationPayload
{
}

/// <summary>
/// A validation payload that scopes the commit to a subset of the staged rows
/// (by <see cref="ImportRow.RowNumber"/>). The pipeline honors it generically:
/// only in-scope rows minus row-scope rejects reach the committer, so a
/// kind-specific scope (such as Massar roster destination-cycle eligibility)
/// needs no pipeline special case. Other row/cell dispositions in the review
/// still apply on top of the scope.
/// </summary>
public interface IScopedValidationPayload : IImportValidationPayload
{
    IReadOnlySet<int> InScopeRowNumbers { get; }
}

public sealed record ImportCommitResult(
    ImportKind Kind,
    string FileName,
    int CommittedRows,
    int SkippedRows,
    IReadOnlyList<RowReject> Rejects,
    ImportSaveState SaveState)
{
    /// <summary>
    /// Grade-import ledger id (design §6.1). Set by <see cref="GradesCommitter"/> so the
    /// audit row can name it and the UI can offer undo.
    /// </summary>
    public int? BatchId { get; init; }

    /// <summary>
    /// General import attempt ledger id (design §6.1). Set by the pipeline orchestration.
    /// </summary>
    public long? ImportBatchId { get; init; }

    /// <summary>
    /// Explicit validated unchanged outcome; not inferred from hash or save state alone.
    /// Contradictory IsNoOp with committed writes or rejects is rejected.
    /// </summary>
    public bool IsNoOp { get; init; }

    /// <summary>
    /// Typed absence summary data, transporting count details to the audit sink.
    /// </summary>
    public AbsenceImportSummary? AbsenceSummary { get; init; }

    public StudentRosterCoverage? StudentCoverage { get; init; }
    public StudentRosterScopeSummary? StudentRosterScope { get; init; }
}

public interface IImportReader
{
    bool CanRead(string fileName);

    /// <summary>Reads rows using the column template of <paramref name="kind"/>. Must not block the caller's thread.</summary>
    Task<IReadOnlyList<ImportRow>> ReadAsync(string path, ImportKind kind, CancellationToken ct = default);
}

/// <summary>Rows plus the self-describing metadata a kind-specific reader found (design §2.1).</summary>
public sealed record ImportReadResult(
    IReadOnlyList<ImportRow> Rows,
    IReadOnlyDictionary<string, string?> Metadata);

/// <summary>
/// A reader that owns one import kind and can return the file's own metadata.
/// When one is registered for a kind, generic readers are never used for it.
/// </summary>
public interface IKindImportReader : IImportReader
{
    ImportKind Kind { get; }

    Task<ImportReadResult> ReadWithMetadataAsync(string path, CancellationToken ct = default);
}

/// <summary>
/// The workbook is readable but is not the template this reader owns. Mapped to
/// TEMPLATE_UNKNOWN instead of the generic FILE_READ_ERROR.
/// </summary>
public sealed class ImportTemplateException : UserFacingException
{
    public ImportTemplateException(string message)
        : base(message)
    {
    }

    public ImportTemplateException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }

    public override string Code => ImportErrorCodes.TemplateUnknown;
}

/// <summary>A reader failure with a stable import contract code.</summary>
public class ImportReadException : UserFacingException
{
    public ImportReadException(string code, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Code = code;
    }

    public override string Code { get; }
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

/// <summary>
/// A validator that needs the self-describing metadata a kind-specific reader found
/// (the NotesCC identity cells). The pipeline prefers this overload for such readers.
/// </summary>
public interface IKindImportValidator : IImportValidator
{
    Task<ImportReviewReport> ValidateAsync(
        IReadOnlyList<ImportRow> rows,
        string fileName,
        ImportContext context,
        IReadOnlyDictionary<string, string?> metadata,
        CancellationToken ct = default);
}

/// <summary>Serializes final validation with competing writes while leaving previews read-only.</summary>
internal interface IImportCommitLock
{
    Task AcquireAsync(
        IReadOnlyList<ImportRow> rows, ImportContext context,
        IReadOnlyDictionary<string, string?> metadata, CancellationToken ct);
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
/// A committer that also needs the reader metadata (the NotesCC destination cells)
/// and the source file hash for its batch record. The pipeline keeps the legacy
/// signature for every other kind.
/// </summary>
public interface IKindImportCommitter : IImportCommitter
{
    Task<ImportCommitResult> CommitAsync(
        IReadOnlyList<ImportRow> validRows,
        ImportReviewReport review,
        ImportContext context,
        IReadOnlyDictionary<string, string?> metadata,
        string? sourceSha256,
        CancellationToken ct = default);
}

/// <summary>
/// Refusal that already has a user-facing import error code (e.g. the grade
/// change-confirmation gate). The pipeline maps it to <see cref="ImportFailure"/>
/// instead of the generic IMPORT_ROLLBACK.
/// </summary>
public sealed class ImportCommitException : UserFacingException
{
    public ImportCommitException(string code, string message = "", Exception? innerException = null)
        : base(message, innerException)
    {
        Code = code;
    }

    public override string Code { get; }
}

/// <summary>
/// Orchestrates read -> preflight -> validate -> (review) -> commit.
/// Preflight checks (year/institution/cycle/template) fail closed before any read.
/// </summary>
public sealed class ImportPipeline
{
    private static readonly IReadOnlyDictionary<string, string?> EmptyMetadata =
        new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

    private readonly IReadOnlyList<IImportReader> _readers;
    private readonly IReadOnlyList<IImportValidator> _validators;
    private readonly IReadOnlyList<IImportCommitter> _committers;
    private readonly IActorProvider _actor;
    private readonly Func<string, string>? _localize;
    private readonly IImportAuditSink? _auditSink;
    private readonly IUnitOfWork? _unitOfWork;
    private readonly Func<Exception, string>? _logFailure;
    private readonly ImportStageStore _stages;
    private readonly IAcademicWriteGuard _guard;
    private readonly IImportBatchStore? _batchStore;
    private readonly TimeProvider _clock;
    private readonly ISessionSwitchGate? _switchGate;
    private readonly Func<ImportCommitResult, CancellationToken, Task>? _beforeDataCommitCallback;

    public ImportPipeline(
        IEnumerable<IImportReader> readers,
        IEnumerable<IImportValidator> validators,
        IEnumerable<IImportCommitter> committers,
        IActorProvider actor,
        Func<string, string>? localize = null,
        IImportAuditSink? auditSink = null,
        IUnitOfWork? unitOfWork = null,
        Func<Exception, string>? logFailure = null,
        ImportStageStore? stages = null,
        IAcademicWriteGuard? guard = null,
        IImportBatchStore? batchStore = null,
        TimeProvider? clock = null,
        ISessionSwitchGate? switchGate = null,
        Func<ImportCommitResult, CancellationToken, Task>? beforeDataCommitCallback = null)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (auditSink is not null && unitOfWork is null)
        {
            throw new ArgumentException(
                "An import audit sink requires a unit of work so the audit row commits or rolls back with the import.",
                nameof(unitOfWork));
        }

        if (batchStore is not null && unitOfWork is null)
        {
            throw new ArgumentException(
                "An import batch store requires a unit of work so data writes and batch completion share a unit.",
                nameof(unitOfWork));
        }

        if (beforeDataCommitCallback is not null && unitOfWork is null)
        {
            throw new ArgumentException(
                "A before-commit callback requires a unit of work so its writes commit or roll back with the import.",
                nameof(beforeDataCommitCallback));
        }

        _readers = readers.ToList();
        _validators = validators.ToList();
        _committers = committers.ToList();
        _actor = actor;
        _localize = localize;
        _auditSink = auditSink;
        _unitOfWork = unitOfWork;
        _logFailure = logFailure;
        _stages = stages ?? new ImportStageStore();
        _batchStore = batchStore;
        _clock = clock ?? TimeProvider.System;
        _switchGate = switchGate;
        _beforeDataCommitCallback = beforeDataCommitCallback;
        _guard = guard ?? new AcademicWriteGuard(actor, () => PermissiveSchoolYearCalendarSnapshot.Instance, _clock);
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

    public async Task<ImportPreview> PreviewAsync(
        ImportKind kind,
        string path,
        ImportContext context,
        CancellationToken ct = default)
    {
        long contextRevision = _stages.ContextRevision;
        if (_switchGate is { IsPreparing: true })
        {
            return Failed(DestinationSwitchFailure(System.IO.Path.GetFileName(path)));
        }

        ImportContext effectiveContext = BindContext(context);

        // Fail closed if destination context is unavailable
        if (string.IsNullOrWhiteSpace(effectiveContext.SchoolYear) || string.IsNullOrWhiteSpace(effectiveContext.CycleCode))
        {
            return Failed(new ImportFailure(
                ImportErrorCodes.DestinationContextUnavailable, ImportSaveState.NoneSaved,
                System.IO.Path.GetFileName(path), DestinationUnavailableDetails(effectiveContext, _localize)));
        }

        AcademicWriteDecision destinationYearDecision = _guard.Evaluate(
            AcademicWriteIntent.ForImport(kind, effectiveContext.SchoolYear));
        if (destinationYearDecision.IsRefused)
        {
            return Failed(new ImportFailure(
                destinationYearDecision.Code!,
                ImportSaveState.NoneSaved,
                System.IO.Path.GetFileName(path),
                [destinationYearDecision.Reason!]));
        }

        // A kind-specific reader owns its kind: the generic readers must never
        // fall back to the student template for a NotesCC grade file (R1.1).
        IKindImportReader? kindReader = _readers
            .OfType<IKindImportReader>()
            .FirstOrDefault(r => r.Kind == kind);
        IImportReader? reader = kindReader is null
            ? _readers.FirstOrDefault(r => r.CanRead(path))
            : kindReader.CanRead(path) ? kindReader : null;
        if (reader is null)
        {
            return Failed(new ImportFailure(
                ImportErrorCodes.InvalidFileStructure, ImportSaveState.NoneSaved,
                System.IO.Path.GetFileName(path), Array.Empty<string>()));
        }

        // Hash before reading so a file rewritten during the read is detected now,
        // instead of being staged under a hash of different bytes.
        string? sourceSha256Before = await TryComputeSourceHashAsync(path, ct).ConfigureAwait(false);

        IReadOnlyList<ImportRow> rows;
        IReadOnlyDictionary<string, string?>? readerMetadata = null;
        try
        {
            if (kindReader is not null)
            {
                ImportReadResult read = await kindReader.ReadWithMetadataAsync(path, ct).ConfigureAwait(false);
                rows = read.Rows;
                readerMetadata = read.Metadata;
            }
            else
            {
                rows = await reader.ReadAsync(path, kind, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ImportReadException ex)
        {
            return Failed(new ImportFailure(
                ex.Code, ImportSaveState.NoneSaved,
                System.IO.Path.GetFileName(path), FailureDetails(ex)));
        }
        catch (ImportTemplateException ex)
        {
            return Failed(new ImportFailure(
                ImportErrorCodes.TemplateUnknown, ImportSaveState.NoneSaved,
                System.IO.Path.GetFileName(path), FailureDetails(ex)));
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
                System.IO.Path.GetFileName(path), Array.Empty<string>()), sourceSha256Before);
        }

        DateTime? fileMtime = null;
        string? sourceSha256 = sourceSha256Before;
        try
        {
            if (System.IO.File.Exists(path))
            {
                fileMtime = System.IO.File.GetLastWriteTimeUtc(path);
                sourceSha256 = await ComputeSourceHashAsync(path, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // Ignore file system time/hash errors: the commit can still rely on the
            // stage and re-validation, and reports any later source change.
        }

        if (sourceSha256Before is not null
            && sourceSha256 is not null
            && !string.Equals(sourceSha256Before, sourceSha256, StringComparison.OrdinalIgnoreCase))
        {
            return Failed(new ImportFailure(
                ImportErrorCodes.SourceChanged, ImportSaveState.NoneSaved,
                System.IO.Path.GetFileName(path), Array.Empty<string>()));
        }

        // Run preflight checks. A kind-specific reader describes the file itself;
        // the generic templates still fall back to the first parsed row.
        SheetMetadata? fileMetadata = null;
        if (readerMetadata is not null)
        {
            fileMetadata = new SheetMetadata(
                MetadataValue(readerMetadata, "school_name") ?? MetadataValue(readerMetadata, "massar.schoolName") ?? string.Empty,
                MetadataValue(readerMetadata, "level") ?? MetadataValue(readerMetadata, "massar.levelLabel") ?? string.Empty,
                MetadataValue(readerMetadata, "section") ?? MetadataValue(readerMetadata, "massar.section") ?? string.Empty,
                MetadataValue(readerMetadata, "schoolYear") ?? MetadataValue(readerMetadata, "massar.yearLabel") ?? string.Empty)
            {
                Extra = readerMetadata,
            };
        }
        else if (rows.Count > 0)
        {
            var firstRow = rows[0];
            firstRow.Values.TryGetValue("school_name", out string? schoolName);
            string? level = MassarStudentCycleClassifier.ExplicitLevel(firstRow.Values);
            string? section = MassarStudentCycleClassifier.ExplicitSection(firstRow.Values);
            firstRow.Values.TryGetValue("schoolYear", out string? schoolYear);
            fileMetadata = new SheetMetadata(
                schoolName ?? string.Empty,
                level ?? string.Empty,
                section ?? string.Empty,
                schoolYear ?? string.Empty)
            {
                Extra = firstRow.Values,
            };
        }

        string? fileSchoolYear = kind == ImportKind.MassarStudents
            ? MassarStudentRosterPolicy.SingleExplicitYear(rows, fileMetadata)
            : fileMetadata?.SchoolYear.Trim();
        if (!string.IsNullOrWhiteSpace(fileSchoolYear))
        {
            bool isValidYearFormat;
            try
            {
                Pencil2.Application.Students.StudentValidation.RequireSchoolYear(fileSchoolYear);
                isValidYearFormat = true;
            }
            catch (Pencil2.Domain.Students.StudentValidationException)
            {
                isValidYearFormat = false;
            }

            if (isValidYearFormat)
            {
                AcademicWriteDecision fileYearDecision = _guard.Evaluate(
                    AcademicWriteIntent.ForImport(kind, fileSchoolYear));
                if (fileYearDecision.IsRefused && fileYearDecision.Code == AcademicWriteGuardErrorCodes.YearClosed)
                {
                    return Failed(new ImportFailure(
                        AcademicWriteGuardErrorCodes.YearClosed,
                        ImportSaveState.NoneSaved,
                        System.IO.Path.GetFileName(path),
                        [fileYearDecision.Reason ?? AcademicWriteGuard.DefaultYearClosedReason]), sourceSha256);
                }
            }
        }

        var preflight = ImportPreflight.Evaluate(
            kind, path, effectiveContext, fileMetadata, rows, fileMtime, effectiveContext.LastImportUtc, _localize);
        if (preflight.IsBlocked)
        {
            return Failed(new ImportFailure(
                preflight.PrimaryErrorCode ?? ImportErrorCodes.Unknown,
                ImportSaveState.NoneSaved,
                System.IO.Path.GetFileName(path),
                preflight.BlockingChecks.Select(c => c.Message ?? c.Code ?? c.Key).ToList())
            {
                Switch = preflight.Switch,
            }, sourceSha256);
        }

        var validator = _validators.FirstOrDefault(v => v.Kind == kind);
        if (validator is null)
        {
            return Failed(new ImportFailure(
                ImportErrorCodes.ImportUnavailable, ImportSaveState.NoneSaved,
                System.IO.Path.GetFileName(path), Array.Empty<string>()), sourceSha256);
        }

        ImportReviewReport review;
        try
        {
            review = await ValidateAsync(
                validator, rows, System.IO.Path.GetFileName(path), effectiveContext, readerMetadata, ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (IsExpectedFailure(ex))
        {
            // Fail closed: a validator that cannot reach its data must never produce a committable review.
            // R11.5: the code must fit the imported kind, never always STUDENTS_UNAVAILABLE.
            string unavailableCode = kind switch
            {
                ImportKind.Grades => ImportErrorCodes.GradesUnavailable,
                ImportKind.Absences => ImportErrorCodes.AbsencesUnavailable,
                ImportKind.MassarStudents => ImportErrorCodes.StudentsUnavailable,
                ImportKind.PprTeachers => ImportErrorCodes.TeachersUnavailable,
                ImportKind.FetTimetable => ImportErrorCodes.TimetableUnavailable,
                _ => ImportErrorCodes.ImportUnavailable,
            };
            return Failed(new ImportFailure(
                unavailableCode, ImportSaveState.NoneSaved,
                System.IO.Path.GetFileName(path), FailureDetails(ex)), sourceSha256);
        }

        if (preflight.WarningChecks.Count > 0)
        {
            review = review with
            {
                Warnings = preflight.WarningChecks
                    .Select(w => new RowReject(-1, w.Code ?? w.Key, w.Message))
                    .Concat(review.Warnings)
                    .ToList(),
            };
        }

        // The typed payload is a fresh-validation artifact: it must not ride
        // along in the staged (preview) review or its memory budget. Commit
        // re-derives it inside the commit transaction.
        if (review.ValidationPayload is not null)
        {
            review = review with { ValidationPayload = null };
        }

        ct.ThrowIfCancellationRequested();
        if (_switchGate is { IsPreparing: true })
        {
            return Failed(DestinationSwitchFailure(System.IO.Path.GetFileName(path)));
        }

        if (!_stages.TryRegister(
            kind,
            System.IO.Path.GetFileName(path),
            path,
            sourceSha256,
            rows,
            review,
            effectiveContext,
            out ImportStageToken? stageToken,
            out string? stageError,
            readerMetadata,
            contextRevision))
        {
            return Failed(new ImportFailure(
                stageError ?? ImportErrorCodes.StageCapacityExceeded,
                ImportSaveState.NoneSaved,
                System.IO.Path.GetFileName(path),
                Array.Empty<string>()));
        }

        return new ImportPreview(review, null, stageToken) { SourceSha256 = sourceSha256 };
    }

    private static ImportPreview Failed(ImportFailure failure, string? sourceSha256 = null) =>
        new(null, failure) { SourceSha256 = sourceSha256 };

    private static ImportFailure DestinationSwitchFailure(string? fileName) => new(
        AcademicWriteGuardErrorCodes.DestinationSwitching, ImportSaveState.NoneSaved, fileName, []);

    /// <summary>
    /// Kind-specific validators receive the reader's metadata; all others keep the
    /// legacy signature (design §5).
    /// </summary>
    private static Task<ImportReviewReport> ValidateAsync(
        IImportValidator validator,
        IReadOnlyList<ImportRow> rows,
        string fileName,
        ImportContext context,
        IReadOnlyDictionary<string, string?>? metadata,
        CancellationToken ct) =>
        validator is IKindImportValidator kindValidator
            ? kindValidator.ValidateAsync(rows, fileName, context, metadata ?? EmptyMetadata, ct)
            : validator.ValidateAsync(rows, fileName, context, ct);

    private static string? MetadataValue(IReadOnlyDictionary<string, string?> metadata, string key) =>
        metadata.TryGetValue(key, out string? value) && !string.IsNullOrWhiteSpace(value)
            ? value.Trim()
            : null;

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

    private static ImportFailure BlockedReviewFailure(ImportReviewReport review) =>
        new(
            (review.Rejects.Count > 0 ? review.Rejects[0].Code : null) ?? ImportErrorCodes.Unknown,
            ImportSaveState.NoneSaved, review.FileName,
            review.Rejects.Select(r => $"السطر {r.RowNumber}: {r.Code}").ToList());

    public Task<(ImportCommitResult? Result, ImportFailure? Failure)> CommitAsync(
        ImportStageToken token,
        CancellationToken ct = default) =>
        CommitAsync(token, changesConfirmed: false, ct);

    /// <summary>
    /// Commits a staged preview. <paramref name="changesConfirmed"/> is R8.4's explicit
    /// confirmation; it is bound into the commit-time context so the committer can
    /// refuse changing stored marks without it.
    /// </summary>
    public async Task<(ImportCommitResult? Result, ImportFailure? Failure)> CommitAsync(
        ImportStageToken token,
        bool changesConfirmed,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(token);
        if (!AccessPolicy.IsAllowed(_actor.Current, Capability.ImportWrite))
        {
            return (null, new ImportFailure(
                ImportErrorCodes.Forbidden, ImportSaveState.NoneSaved, null, Array.Empty<string>()));
        }

        if (_switchGate is { IsPreparing: true })
        {
            return (null, DestinationSwitchFailure(null));
        }

        ActorContext currentActor = _actor.Current;
        ImportStage? stage = _stages.Claim(token, out string? claimError);
        if (stage is null)
        {
            string refusalCode = claimError ?? ImportErrorCodes.StageExpired;
            return (null, await RecordUnstagedRefusalAsync(currentActor, refusalCode).ConfigureAwait(false));
        }

        if (stage.Context.ActorUserId != 0 && stage.Context.ActorUserId != currentActor.UserId)
        {
            _stages.Release(token);
            return (null, await RecordUnstagedRefusalAsync(currentActor, ImportErrorCodes.Forbidden).ConfigureAwait(false));
        }

        long? startedBatchId = null;
        if (_batchStore is not null)
        {
            ImportBatch batch = CreateStartedBatch(currentActor, stage);

            try
            {
                startedBatchId = await _batchStore.CreateStartedAsync(batch, ct).ConfigureAwait(false);
            }
            catch
            {
                _stages.Release(token);
                throw;
            }
        }

        bool used = false;
        bool dataUnitStarted = false;
        try
        {
            string currentCycle = AccessPolicy.RequireCycle(currentActor);
            if (!string.IsNullOrWhiteSpace(stage.Context.CycleCode)
                && !string.Equals(stage.Context.CycleCode.Trim(), currentCycle, StringComparison.OrdinalIgnoreCase))
            {
                return (null, await FinishAttemptAsync(
                    startedBatchId,
                    new ImportBatchCompletion(
                        ImportBatchStatus.Rejected,
                        _clock.GetUtcNow().UtcDateTime,
                        CommittedCount: 0,
                        SkippedCount: 0,
                        RejectedCount: 0,
                        ErrorCode: ImportErrorCodes.CycleMismatch),
                    new ImportFailure(
                        ImportErrorCodes.CycleMismatch, ImportSaveState.NoneSaved, stage.FileName, Array.Empty<string>()),
                    dataUnitStarted: false).ConfigureAwait(false));
            }

            AcademicWriteDecision commitDecision = _guard.Evaluate(
                AcademicWriteIntent.ForImport(stage.Kind, stage.Context.SchoolYear));
            if (commitDecision.IsRefused)
            {
                return (null, await FinishAttemptAsync(
                    startedBatchId,
                    new ImportBatchCompletion(
                        ImportBatchStatus.Rejected,
                        _clock.GetUtcNow().UtcDateTime,
                        CommittedCount: 0,
                        SkippedCount: 0,
                        RejectedCount: 0,
                        ErrorCode: commitDecision.Code),
                    new ImportFailure(
                        commitDecision.Code!,
                        ImportSaveState.NoneSaved,
                        stage.FileName,
                        [commitDecision.Reason!]),
                    dataUnitStarted: false).ConfigureAwait(false));
            }

            try
            {
                if (!await SourceMatchesStageAsync(stage, ct).ConfigureAwait(false))
                {
                    return (null, await FinishAttemptAsync(
                        startedBatchId,
                        new ImportBatchCompletion(
                            ImportBatchStatus.Rejected,
                            _clock.GetUtcNow().UtcDateTime,
                            CommittedCount: 0,
                            SkippedCount: 0,
                            RejectedCount: 0,
                            ErrorCode: ImportErrorCodes.SourceChanged),
                        new ImportFailure(
                            ImportErrorCodes.SourceChanged, ImportSaveState.NoneSaved,
                            stage.FileName, Array.Empty<string>()),
                        dataUnitStarted: false).ConfigureAwait(false));
                }

                if (!stage.Review.CanCommit)
                {
                    ImportFailure blockedFailure = BlockedReviewFailure(stage.Review);
                    return (null, await FinishAttemptAsync(
                        startedBatchId,
                        new ImportBatchCompletion(
                            ImportBatchStatus.Rejected,
                            _clock.GetUtcNow().UtcDateTime,
                            CommittedCount: 0,
                            SkippedCount: 0,
                            RejectedCount: stage.Review.Rejects.Count,
                            ErrorCode: blockedFailure.Code),
                        blockedFailure,
                        dataUnitStarted: false).ConfigureAwait(false));
                }

                var committer = _committers.FirstOrDefault(c => c.Kind == stage.Kind);
                if (committer is null)
                {
                    return (null, await FinishAttemptAsync(
                        startedBatchId,
                        new ImportBatchCompletion(
                            ImportBatchStatus.Rejected,
                            _clock.GetUtcNow().UtcDateTime,
                            CommittedCount: 0,
                            SkippedCount: 0,
                            RejectedCount: 0,
                            ErrorCode: ImportErrorCodes.ImportUnavailable),
                        new ImportFailure(
                            ImportErrorCodes.ImportUnavailable, ImportSaveState.NoneSaved,
                            stage.FileName, Array.Empty<string>()),
                        dataUnitStarted: false).ConfigureAwait(false));
                }

                ImportContext commitContext = stage.Context with { ChangesConfirmed = changesConfirmed };
                ImportCommitResult? result = null;
                ImportFailure? failure = null;

                if (_unitOfWork is null)
                {
                    (result, failure) = await CommitValidatedAsync(
                        committer, stage, commitContext, startedBatchId, ct).ConfigureAwait(false);
                }
                else
                {
                    try
                    {
                        await _unitOfWork.ExecuteAsync(async unitToken =>
                        {
                            dataUnitStarted = true;
                            (ImportCommitResult? committed, ImportFailure? denied) =
                                await CommitValidatedAsync(committer, stage, commitContext, startedBatchId, unitToken).ConfigureAwait(false);

                            if (denied is not null)
                            {
                                throw new CommitRefusedException(denied);
                            }

                            if (_beforeDataCommitCallback is not null)
                            {
                                // Runs inside the data unit, after the committer, audit row
                                // and terminal batch completion, so a caller recording its
                                // replay outcome here commits or rolls back with the import.
                                ArgumentNullException.ThrowIfNull(committed);
                                await _beforeDataCommitCallback(committed, unitToken).ConfigureAwait(false);
                            }

                            result = committed;
                        }, ct).ConfigureAwait(false);
                    }
                    catch (CommitRefusedException ex)
                    {
                        failure = ex.Failure;
                    }
                }

                if (failure is not null)
                {
                    return (null, await FinishAttemptAsync(
                        startedBatchId,
                        new ImportBatchCompletion(
                            failure.Code == ImportErrorCodes.ImportRollback ? ImportBatchStatus.Failed : ImportBatchStatus.Rejected,
                            _clock.GetUtcNow().UtcDateTime,
                            CommittedCount: 0,
                            SkippedCount: 0,
                            RejectedCount: failure.Code == ImportErrorCodes.ImportRollback ? 0 : failure.Details.Count,
                            ErrorCode: failure.Code),
                        failure,
                        dataUnitStarted).ConfigureAwait(false));
                }

                _stages.Complete(token);
                used = true;
                return (result, null);
            }
            catch (AuthorizationException exception)
            {
                return (null, await FinishAttemptAsync(
                    startedBatchId,
                    new ImportBatchCompletion(
                        ImportBatchStatus.Rejected, _clock.GetUtcNow().UtcDateTime,
                        ErrorCode: exception.Code),
                    new ImportFailure(
                        exception.Code, ImportSaveState.NoneSaved,
                        stage.FileName, FailureDetails(exception)),
                    dataUnitStarted).ConfigureAwait(false));
            }
            catch (OperationCanceledException)
            {
                if (!dataUnitStarted || DataTransactionRolledBack())
                {
                    await FinalizeOutcomeAsync(startedBatchId, new ImportBatchCompletion(
                        ImportBatchStatus.Cancelled,
                        _clock.GetUtcNow().UtcDateTime,
                        CommittedCount: 0,
                        SkippedCount: 0,
                        RejectedCount: 0)).ConfigureAwait(false);
                }

                throw;
            }
            catch (ImportCommitException ex)
            {
                return (null, await FinishAttemptAsync(
                    startedBatchId,
                    new ImportBatchCompletion(
                        ImportBatchStatus.Rejected,
                        _clock.GetUtcNow().UtcDateTime,
                        CommittedCount: 0,
                        SkippedCount: 0,
                        RejectedCount: 0,
                        ErrorCode: ex.Code),
                    new ImportFailure(
                        ex.Code, ImportSaveState.NoneSaved, stage.FileName, FailureDetails(ex)),
                    dataUnitStarted).ConfigureAwait(false));
            }
            catch (Exception ex) when (IsExpectedFailure(ex))
            {
                return (null, await FinishAttemptAsync(
                    startedBatchId,
                    new ImportBatchCompletion(
                        ImportBatchStatus.Failed,
                        _clock.GetUtcNow().UtcDateTime,
                        CommittedCount: 0,
                        SkippedCount: 0,
                        RejectedCount: 0,
                        ErrorCode: ImportErrorCodes.ImportRollback),
                    new ImportFailure(
                        ImportErrorCodes.ImportRollback, ImportSaveState.NoneSaved,
                        stage.FileName, FailureDetails(ex)),
                    dataUnitStarted).ConfigureAwait(false));
            }
            catch (Exception)
            {
                if (!dataUnitStarted || DataTransactionRolledBack())
                {
                    await FinalizeOutcomeAsync(startedBatchId, new ImportBatchCompletion(
                        ImportBatchStatus.Failed,
                        _clock.GetUtcNow().UtcDateTime,
                        CommittedCount: 0,
                        SkippedCount: 0,
                        RejectedCount: 0,
                        ErrorCode: ImportErrorCodes.ImportRollback)).ConfigureAwait(false);
                }

                throw;
            }
        }
        catch (AuthorizationException exception)
        {
            await FinalizeOutcomeAsync(startedBatchId, new ImportBatchCompletion(
                ImportBatchStatus.Rejected,
                _clock.GetUtcNow().UtcDateTime,
                ErrorCode: exception.Code)).ConfigureAwait(false);
            throw;
        }
        finally
        {
            if (!used)
            {
                _stages.Release(token);
            }
        }
    }

    /// <summary>
    /// Task 19: the validator runs again inside the commit unit, and the committer
    /// sees only rows the fresh review still accepts.
    /// </summary>
    private async Task<(ImportCommitResult? Result, ImportFailure? Failure)> CommitValidatedAsync(
        IImportCommitter committer,
        ImportStage stage,
        ImportContext context,
        long? batchId,
        CancellationToken ct)
    {
        var validator = _validators.FirstOrDefault(v => v.Kind == stage.Kind);
        if (validator is null)
        {
            return (null, new ImportFailure(
                ImportErrorCodes.ImportUnavailable, ImportSaveState.NoneSaved,
                stage.FileName, Array.Empty<string>())
            {
                ImportBatchId = batchId,
            });
        }

        ImportReviewReport review;
        try
        {
            if (committer is IImportCommitLock commitLock)
            {
                await commitLock.AcquireAsync(stage.Rows, context, stage.Metadata ?? EmptyMetadata, ct)
                    .ConfigureAwait(false);
            }

            review = await ValidateAsync(
                validator, stage.Rows, stage.FileName, context, stage.Metadata, ct)
                .ConfigureAwait(false);
        }
        catch (AuthorizationException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (IsExpectedFailure(ex))
        {
            return (null, new ImportFailure(
                ImportErrorCodes.ImportRollback, ImportSaveState.NoneSaved,
                stage.FileName, FailureDetails(ex))
            {
                ImportBatchId = batchId,
            });
        }

        if (!review.CanCommit)
        {
            return (null, BlockedReviewFailure(review) with { ImportBatchId = batchId });
        }

        // The view-model asks for these acknowledgements; the commit layer must
        // enforce them too. Re-check the fresh review so a warning that appeared
        // after the preview cannot slip through unconfirmed.
        if (!context.ChangesConfirmed)
        {
            string? unconfirmedCode = UnconfirmedAcknowledgement(stage.Review, review);
            if (unconfirmedCode is not null)
            {
                return (null, new ImportFailure(
                    unconfirmedCode, ImportSaveState.NoneSaved,
                    stage.FileName, Array.Empty<string>())
                {
                    ImportBatchId = batchId,
                });
            }
        }

        // If fresh validation targets an assessment the reviewed output did not target,
        // the staged review is stale: require a fresh preview instead of applying it.
        // (A write that fresh validation no longer needs, e.g. a database conflict that
        // already holds the value, is not a drift and may proceed.)
        if (stage.Kind == ImportKind.Grades && GradeAssessmentDrift(stage.Review.Diff, review.Diff))
        {
            return (null, new ImportFailure(
                ImportErrorCodes.AssessmentChanged, ImportSaveState.NoneSaved,
                stage.FileName, Array.Empty<string>())
            {
                ImportBatchId = batchId,
            });
        }

        // R7.1: only row-scope rejects drop a whole student row. A cell-scope
        // reject (Field set) is applied by the committer so sibling cells still import.
        var invalidRows = new HashSet<int>(
            review.Rejects
                .Where(r => r.RowNumber > 0 && r.Field is null)
                .Select(r => r.RowNumber));
        // Generic typed scoping: a fresh-validation payload may restrict the
        // staged rows to its in-scope row numbers (e.g. Massar roster
        // destination-cycle eligibility, derived above inside this commit
        // transaction). Row-scope rejects still drop their rows on top.
        IReadOnlyList<ImportRow> scopeRows = review.ValidationPayload is IScopedValidationPayload scopedPayload
            ? stage.Rows.Where(r => scopedPayload.InScopeRowNumbers.Contains(r.RowNumber)).ToList()
            : stage.Rows;
        IReadOnlyList<ImportRow> validRows = scopeRows
            .Where(r => !invalidRows.Contains(r.RowNumber))
            .ToList();

        ImportCommitResult result = committer is IKindImportCommitter kindCommitter
            ? await kindCommitter.CommitAsync(
                validRows, review, context, stage.Metadata ?? EmptyMetadata, stage.SourceSha256, ct)
                .ConfigureAwait(false)
            : await committer.CommitAsync(validRows, review, context, ct).ConfigureAwait(false);

        if (result.StudentCoverage is null && review.StudentCoverage is not null)
        {
            result = result with { StudentCoverage = review.StudentCoverage };
        }

        if (result.StudentRosterScope is null && review.StudentRosterScope is not null)
        {
            result = result with { StudentRosterScope = review.StudentRosterScope };
        }

        if (batchId.HasValue)
        {
            result = result with { ImportBatchId = batchId.Value };
        }

        if (result.IsNoOp && (result.CommittedRows > 0 || result.Rejects.Count > 0 || result.SaveState != ImportSaveState.NoneSaved))
        {
            throw new InvalidOperationException(
                "A committer returned a contradictory IsNoOp result with committed rows, rejects, or saved state.");
        }

        if (_auditSink is not null && result.SaveState != ImportSaveState.NoneSaved)
        {
            await _auditSink.RecordCommittedAsync(result, context, ct).ConfigureAwait(false);
        }

        if (_batchStore is not null && batchId.HasValue)
        {
            DateTime finishUtc = _clock.GetUtcNow().UtcDateTime;
            ImportBatchCompletion completion = ImportBatchOutcomes.FromResult(result, finishUtc);
            bool completed = await _batchStore.CompleteAsync(batchId.Value, completion, ct).ConfigureAwait(false);
            if (!completed)
            {
                throw new InvalidOperationException(
                    $"Failed to complete import batch {batchId.Value} in the store.");
            }
        }

        return (result, null);
    }

    private ImportBatch CreateStartedBatch(ActorContext actor, ImportStage? stage) => new()
    {
        ActorUserId = actor.UserId,
        Kind = stage?.Kind.ToString(),
        SchoolYear = stage?.Context.SchoolYear,
        CycleCode = stage?.Context.CycleCode,
        SourceFileName = stage?.FileName,
        SourceSha256 = stage?.SourceSha256,
        ExecutorInstanceId = ImportExecutorIdentity.Current,
        StartedAtUtc = _clock.GetUtcNow().UtcDateTime,
    };

    private async Task<ImportFailure> RecordUnstagedRefusalAsync(ActorContext actor, string code)
    {
        long? batchId = null;
        if (_batchStore is not null)
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try
            {
                batchId = await _batchStore.CreateStartedAsync(CreateStartedBatch(actor, null), cleanup.Token).ConfigureAwait(false);
                await _batchStore.CompleteAsync(batchId.Value, new ImportBatchCompletion(
                    ImportBatchStatus.Rejected, _clock.GetUtcNow().UtcDateTime, ErrorCode: code), cleanup.Token).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                // Ledger cleanup must not replace the original refusal contract.
                _logFailure?.Invoke(exception);
            }
        }

        return new ImportFailure(code, ImportSaveState.NoneSaved, null, Array.Empty<string>()) { ImportBatchId = batchId };
    }

    private async Task FinalizeOutcomeAsync(long? batchId, ImportBatchCompletion completion)
    {
        if (_batchStore is null || !batchId.HasValue)
        {
            return;
        }

        await TryFinalizeAsync(batchId.Value, completion).ConfigureAwait(false);
    }

    /// <summary>
    /// Records a terminal outcome after a verified data-transaction rollback when the
    /// data unit had started. An unverified rollback, or a terminal write that does
    /// not land, leaves the attempt <c>Started</c> and returns an unconfirmed failure
    /// carrying the attempt id. No path here starts another attempt.
    /// </summary>
    private async Task<ImportFailure> FinishAttemptAsync(
        long? batchId,
        ImportBatchCompletion completion,
        ImportFailure failure,
        bool dataUnitStarted)
    {
        if (batchId is null)
        {
            return failure with { OutcomeConfirmed = true };
        }

        if (dataUnitStarted && !DataTransactionRolledBack())
        {
            return UnconfirmedFailure(batchId.Value, failure.FileName);
        }

        bool recorded = await TryFinalizeAsync(batchId.Value, completion).ConfigureAwait(false);
        if (!recorded)
        {
            return UnconfirmedFailure(batchId.Value, failure.FileName);
        }

        return failure with { ImportBatchId = batchId, OutcomeConfirmed = true };
    }

    private bool DataTransactionRolledBack() =>
        _unitOfWork is IDataTransactionObservation observed && observed.LastDataTransactionRolledBack;

    private static ImportFailure UnconfirmedFailure(long batchId, string? fileName) =>
        new(
            ImportErrorCodes.AttemptOutcomeUnconfirmed,
            ImportSaveState.NoneSaved,
            fileName,
            [])
        {
            ImportBatchId = batchId,
            OutcomeConfirmed = false,
        };

    private async Task<bool> TryFinalizeAsync(long batchId, ImportBatchCompletion completion)
    {
        if (_batchStore is null)
        {
            return false;
        }

        using var cleanupCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            return await _batchStore.CompleteAsync(batchId, completion, cleanupCts.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logFailure?.Invoke(ex);
            return false;
        }
    }

    private sealed class CommitRefusedException(ImportFailure failure) : Exception
    {
        public ImportFailure Failure { get; } = failure;
    }

    /// <summary>
    /// True when the fresh grade diff targets a (student, assessment) write that the
    /// staged review did not target. The comparison uses the canonical assessment code;
    /// a legacy label-only change is mapped to its code, and an unresolvable label is
    /// compared as-is so an unknown identity still shows up as drift.
    /// </summary>
    private static bool GradeAssessmentDrift(GradeDiff? staged, GradeDiff? fresh)
    {
        if (fresh is null || fresh.Changes.Count == 0)
        {
            return false;
        }

        if (staged is null)
        {
            return true;
        }

        var stagedTargets = new HashSet<(string Student, string Assessment)>(
            staged.Changes.Select(GradeTargetPair));
        return fresh.Changes
            .Select(GradeTargetPair)
            .Any(pair => !stagedTargets.Contains(pair));
    }

    private static (string Student, string Assessment) GradeTargetPair(GradeChange change)
    {
        string student = ImportNormalizer.NormalizeStudentCode(change.StudentCode);
        string assessment = !string.IsNullOrWhiteSpace(change.AssessmentCode)
            ? change.AssessmentCode.Trim()
            : ResolveAssessmentCodeFromLabel(change.Assessment)
                ?? ImportNormalizer.NormalizeKey(change.Assessment);
        return (student, assessment);
    }

    private static string? ResolveAssessmentCodeFromLabel(string? label)
    {
        string normalized = ImportNormalizer.NormalizeKey(label);
        return NotesCcAssessments.All.FirstOrDefault(assessment =>
            !assessment.IsIgnored
            && string.Equals(
                ImportNormalizer.NormalizeKey(assessment.HeaderAr),
                normalized,
                StringComparison.Ordinal))?.Code;
    }

    private static string? UnconfirmedAcknowledgement(
        ImportReviewReport staged,
        ImportReviewReport fresh)
    {
        string[] codes =
        [
            FetTimetableErrorCodes.ReplacesExisting,
            ImportErrorCodes.InstitutionCodeMismatch,
        ];
        return codes.FirstOrDefault(code =>
            staged.Warnings.Any(warning => warning.Code == code)
            || fresh.Warnings.Any(warning => warning.Code == code));
    }

    private static async Task<bool> SourceMatchesStageAsync(ImportStage stage, CancellationToken ct)
    {
        var companion = ReadCompanionIntegrityMetadata(stage.Metadata);
        if (!companion.IsValid)
        {
            return false;
        }

        if (stage.SourceSha256 is null && companion.Path is null)
        {
            return true;
        }

        try
        {
            return (stage.SourceSha256 is null
                    || await HashMatchesAsync(stage.SourcePath, stage.SourceSha256, ct).ConfigureAwait(false))
                && (companion.Path is null
                    || await HashMatchesAsync(companion.Path, companion.Sha256!, ct).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // If either staged input cannot be re-read, the previewed bytes cannot be trusted.
            return false;
        }
    }

    private static (bool IsValid, string? Path, string? Sha256) ReadCompanionIntegrityMetadata(
        IReadOnlyDictionary<string, string?>? metadata)
    {
        if (metadata is null)
        {
            return (true, null, null);
        }

        bool hasPath = metadata.TryGetValue("companion_path", out string? companionPath);
        bool hasSha256 = metadata.TryGetValue("companion_sha256", out string? companionSha256);
        if (!hasPath && !hasSha256)
        {
            return (true, null, null);
        }

        bool isValid = hasPath && hasSha256
            && !string.IsNullOrWhiteSpace(companionPath)
            && !string.IsNullOrWhiteSpace(companionSha256);
        return (isValid, companionPath, companionSha256);
    }

    private static async Task<bool> HashMatchesAsync(string path, string expectedSha256, CancellationToken ct)
    {
        string? currentSha256 = await ComputeSourceHashAsync(path, ct).ConfigureAwait(false);
        return string.Equals(currentSha256, expectedSha256, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Discards a preview handle while allowing an already claimed commit to finish.
    /// </summary>
    public void DiscardStage(ImportStageToken? token)
    {
        if (token is not null)
        {
            _stages.Discard(token);
        }
    }

    /// <summary>Invalidates pending preview stages without touching in-flight commits.</summary>
    public int InvalidatePendingStages() => _stages.InvalidatePending();

    /// <summary>Registers preset reviews for view-model tests without reading a file.</summary>
    public ImportStageToken RegisterStageForTesting(
        ImportKind kind,
        string fileName,
        IReadOnlyList<ImportRow> rows,
        ImportReviewReport review,
        ImportContext context,
        IReadOnlyDictionary<string, string?>? metadata = null)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(review);
        ImportContext effectiveContext = BindContext(context);
        return _stages.Register(
            kind, fileName, string.Empty, null, rows, review, effectiveContext, metadata);
    }

    private static async Task<string?> ComputeSourceHashAsync(string path, CancellationToken ct)
    {
        await using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 81_920, FileOptions.Asynchronous | FileOptions.SequentialScan);
        byte[] hash = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash);
    }

    private static async Task<string?> TryComputeSourceHashAsync(string path, CancellationToken ct)
    {
        try
        {
            return System.IO.File.Exists(path)
                ? await ComputeSourceHashAsync(path, ct).ConfigureAwait(false)
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
