// M11: import-center pipeline (parser -> validator -> commit). Spec:
// js/import-center/* (import-readers, import-type-check, import-preflight-policy,
// students/grades-import-parser, normalize) + settings-imports page. Flows:
// Massar students, PPR teachers, FET timetable, grades. Single transaction per
// batch; rejects are reported, never auto-fixed; idempotent re-run by legacy key.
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

/// <param name="Roles">
/// Stored role slugs of the acting user. Commit fails closed when null/empty or viewer-only
/// (same rule as <c>ActorContext.RequireWriteRole</c>).
/// </param>
/// <param name="LastImportUtc">Time of the last successful import of this kind (stale-file preflight); null if none.</param>
public sealed record ImportContext(
    string SchoolYear,
    string InstitutionCode,
    string CycleCode,
    int ActorUserId,
    IReadOnlySet<string>? Roles = null,
    DateTime? LastImportUtc = null)
{
    public bool CanWrite =>
        Roles is { Count: > 0 } && !(Roles.Count == 1 && Roles.Contains("viewer"));
}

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

    public ImportPipeline(
        IEnumerable<IImportReader> readers,
        IEnumerable<IImportValidator> validators,
        IEnumerable<IImportCommitter> committers)
    {
        _readers = readers.ToList();
        _validators = validators.ToList();
        _committers = committers.ToList();
    }

    public IReadOnlyList<IImportReader> Readers => _readers;
    public IReadOnlyList<IImportValidator> Validators => _validators;
    public IReadOnlyList<IImportCommitter> Committers => _committers;

    private static readonly string[] DestinationUnavailableDetails = new[] { "Destination school year or cycle is not specified." };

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
        // Fail closed if destination context is unavailable
        if (string.IsNullOrWhiteSpace(context.SchoolYear) || string.IsNullOrWhiteSpace(context.CycleCode))
        {
            return Failed(new ImportFailure(
                ImportErrorCodes.DestinationContextUnavailable, ImportSaveState.NoneSaved,
                System.IO.Path.GetFileName(path), DestinationUnavailableDetails));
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
        catch (Exception ex)
        {
            return Failed(new ImportFailure(
                ImportErrorCodes.FileReadError, ImportSaveState.NoneSaved,
                System.IO.Path.GetFileName(path), Array.Empty<string>(), ex.Message));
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
        catch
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

        var preflight = ImportPreflight.Evaluate(kind, path, context, fileMetadata, rows, fileMtime, context.LastImportUtc);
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
            review = await validator.ValidateAsync(rows, System.IO.Path.GetFileName(path), context, ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Fail closed: a validator that cannot reach its data must never produce a committable review.
            return Failed(new ImportFailure(
                ImportErrorCodes.StudentsUnavailable, ImportSaveState.NoneSaved,
                System.IO.Path.GetFileName(path), Array.Empty<string>(), ex.Message));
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

    public async Task<(ImportCommitResult? Result, ImportFailure? Failure)> CommitAsync(
        ImportKind kind,
        IReadOnlyList<ImportRow> validRows,
        ImportReviewReport review,
        ImportContext context,
        CancellationToken ct = default)
    {
        if (!context.CanWrite)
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
            var result = await committer.CommitAsync(validRows, review, context, ct).ConfigureAwait(false);
            return (result, null);
        }
        catch (Exception ex)
        {
            return (null, new ImportFailure(
                ImportErrorCodes.ImportRollback, ImportSaveState.NoneSaved,
                review.FileName, Array.Empty<string>(), ex.Message));
        }
    }
}
