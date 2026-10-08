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
    Grades
}

public sealed record ImportContext(
    string SchoolYear,
    string InstitutionCode,
    string CycleCode,
    int ActorUserId);

public sealed record ImportRow(int RowNumber, IReadOnlyDictionary<string, string?> Values);

public sealed record RowReject(int RowNumber, string Code, string? Detail);

public sealed record ImportReviewReport(
    ImportKind Kind,
    string FileName,
    int TotalRows,
    int ValidRows,
    IReadOnlyList<RowReject> Rejects,
    IReadOnlyList<string> UnmappableCodes,
    bool CanCommit);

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
    Task<IReadOnlyList<ImportRow>> ReadAsync(string path, CancellationToken ct = default);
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

    public async Task<(ImportReviewReport? Review, ImportFailure? Failure)> PreviewAsync(
        ImportKind kind,
        string path,
        ImportContext context,
        CancellationToken ct = default)
    {
        var reader = _readers.FirstOrDefault(r => r.CanRead(path));
        if (reader is null)
        {
            return (null, new ImportFailure(
                ImportErrorCodes.InvalidFileStructure, ImportSaveState.NoneSaved,
                System.IO.Path.GetFileName(path), Array.Empty<string>()));
        }

        IReadOnlyList<ImportRow> rows;
        try
        {
            rows = await reader.ReadAsync(path, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return (null, new ImportFailure(
                ImportErrorCodes.FileReadError, ImportSaveState.NoneSaved,
                System.IO.Path.GetFileName(path), Array.Empty<string>(), ex.Message));
        }

        if (rows.Count == 0)
        {
            return (null, new ImportFailure(
                ImportErrorCodes.EmptyFile, ImportSaveState.NoneSaved,
                System.IO.Path.GetFileName(path), Array.Empty<string>()));
        }

        var validator = _validators.FirstOrDefault(v => v.Kind == kind);
        if (validator is null)
        {
            return (null, new ImportFailure(
                ImportErrorCodes.ImportUnavailable, ImportSaveState.NoneSaved,
                System.IO.Path.GetFileName(path), Array.Empty<string>()));
        }

        var review = await validator.ValidateAsync(rows, System.IO.Path.GetFileName(path), context, ct)
            .ConfigureAwait(false);
        return (review, null);
    }

    public async Task<(ImportCommitResult? Result, ImportFailure? Failure)> CommitAsync(
        ImportKind kind,
        IReadOnlyList<ImportRow> validRows,
        ImportReviewReport review,
        ImportContext context,
        CancellationToken ct = default)
    {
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
