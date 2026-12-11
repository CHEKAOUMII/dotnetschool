// Pencil2 — NotesCC grade committer (design §5.2/§6/§9). It maps the validator's
// accepted cells to GradeRecords (one per cell), enforces the change-confirmation
// gate, saves through GradeService, and writes the batch + per-cell undo ledger in
// the same unit of work. The audit row is written by the pipeline in that unit.
using System.Globalization;
using Pencil2.Application.Data;
using Pencil2.Application.Grades;
using Pencil2.Application.ImportCenter.NotesCc;
using Pencil2.Domain.Grading;

namespace Pencil2.Application.ImportCenter;

public sealed class GradesCommitter : IKindImportCommitter
{
    private static readonly IReadOnlyDictionary<string, string?> EmptyMetadata =
        new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

    private readonly GradeService _grades;
    private readonly IGradeImportStore _importStore;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _clock;

    public GradesCommitter(
        GradeService grades,
        IGradeImportStore importStore,
        IUnitOfWork unitOfWork,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(grades);
        ArgumentNullException.ThrowIfNull(importStore);
        ArgumentNullException.ThrowIfNull(unitOfWork);
        _grades = grades;
        _importStore = importStore;
        _unitOfWork = unitOfWork;
        _clock = clock ?? TimeProvider.System;
    }

    public ImportKind Kind => ImportKind.Grades;

    public Task<ImportCommitResult> CommitAsync(
        IReadOnlyList<ImportRow> validRows,
        ImportReviewReport review,
        ImportContext context,
        CancellationToken ct = default) =>
        CommitAsync(validRows, review, context, EmptyMetadata, sourceSha256: null, ct);

    public Task<ImportCommitResult> CommitAsync(
        IReadOnlyList<ImportRow> validRows,
        ImportReviewReport review,
        ImportContext context,
        IReadOnlyDictionary<string, string?> metadata,
        string? sourceSha256,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(validRows);
        ArgumentNullException.ThrowIfNull(review);
        ArgumentNullException.ThrowIfNull(context);
        metadata ??= EmptyMetadata;

        // The committer may be called directly (tests/tools); joining the ambient
        // unit is a no-op when the pipeline already opened one.
        return _unitOfWork.ExecuteAsync(
            token => CommitCoreAsync(validRows, review, context, metadata, sourceSha256, token),
            ct);
    }

    private async Task<ImportCommitResult> CommitCoreAsync(
        IReadOnlyList<ImportRow> validRows,
        ImportReviewReport review,
        ImportContext context,
        IReadOnlyDictionary<string, string?> metadata,
        string? sourceSha256,
        CancellationToken ct)
    {
        GradeDiff diff = review.Diff
            ?? throw new ImportCommitException(
                ImportErrorCodes.ImportUnavailable, "The grades review is missing its diff.");

        // R8.4: stored marks may only change after the explicit confirmation. The
        // view-model checks it too; this is the authority that protects the data.
        if (diff.Changed > 0 && !context.ChangesConfirmed)
        {
            throw new ImportCommitException(ImportErrorCodes.GradeChangesUnconfirmed);
        }

        // Reuse the fresh validator's pure metadata resolutions when present;
        // otherwise resolve here (direct calls). The undo ledger below is
        // unchanged: batch/changes still derive from the stored-write results.
        string? subjectCode;
        string? subjectLabel;
        string? semester;
        if (review.ValidationPayload is GradesValidationPayload payload
            && !string.IsNullOrWhiteSpace(payload.SubjectCode)
            && !string.IsNullOrWhiteSpace(payload.SubjectLabel)
            && payload.Semester is NotesCcSemester.First or NotesCcSemester.Second)
        {
            subjectCode = payload.SubjectCode;
            subjectLabel = payload.SubjectLabel;
            semester = payload.Semester;
        }
        else
        {
            NotesCcSubjectResolution subject = NotesCcSubjectResolver.Resolve(metadata);
            subjectCode = subject.Code;
            subjectLabel = subject.Label;
            semester = NotesCcSemester.Resolve(MetadataValue(metadata, NotesCcMetadataKeys.Session));
            if (!subject.IsResolved || subjectCode is null || subjectLabel is null)
            {
                throw new ImportCommitException(ImportErrorCodes.SubjectUnresolved);
            }
        }

        if (semester is null)
        {
            throw new ImportCommitException(ImportErrorCodes.SemesterUnresolved);
        }

        string? section = MetadataValue(metadata, NotesCcMetadataKeys.Section);
        Dictionary<string, ImportRow> rowByCode = LastRowByCode(validRows);
        var records = new List<GradeRecord>(diff.Changes.Count);
        foreach (GradeChange change in diff.Changes)
        {
            string code = ImportNormalizer.NormalizeStudentCode(change.StudentCode);
            if (code.Length == 0 || !rowByCode.TryGetValue(code, out ImportRow? row))
            {
                // The diff and the accepted rows must agree; anything else is a
                // contradiction and must never be written partially.
                throw new ImportCommitException(ImportErrorCodes.UnknownStudentCodes);
            }

            // The canonical code is the write identity: a display-label change with the
            // same code cannot redirect this write. The label alone is a legacy fallback
            // restricted to the known NotesCC headers; unknown or missing identities fail.
            NotesCcAssessment? assessment = ResolveAssessment(change);
            if (assessment is null || assessment.IsIgnored || assessment.LegacySuffix is null)
            {
                throw new ImportCommitException(ImportErrorCodes.AssessmentUnresolved);
            }

            records.Add(new GradeRecord
            {
                SchoolYear = context.SchoolYear,
                CycleCode = context.CycleCode,
                StudentCode = code,
                Section = section,
                // R9.4: dual-write the legacy suffix so existing consumers keep
                // reading the same shape (design §6.3).
                Subject = subjectLabel! + assessment.LegacySuffix,
                SubjectCode = subjectCode,
                Assessment = assessment.Code,
                Grade = change.NewGrade,
                Absence = change.NewAbsence,
                HasCellValue = true,
                Semester = semester,
                MassarStudentId = MassarStudentId(row),
                SourceFileName = review.FileName,
                SourceSha256 = sourceSha256,
            });
        }

        if (records.Count == 0)
        {
            bool isNoOp = review.Rejects.Count == 0 && (diff.Unchanged > 0 || diff.Kept > 0);
            return new ImportCommitResult(
                Kind,
                review.FileName,
                CommittedRows: 0,
                SkippedRows: review.Rejects.Count,
                Rejects: review.Rejects,
                SaveState: ImportSaveState.NoneSaved)
            {
                IsNoOp = isNoOp,
            };
        }

        List<string> subjectLabels = [.. records
            .Select(record => record.Subject)
            .Distinct(StringComparer.Ordinal)];
        await _importStore.EnsureSubjectsAsync(subjectLabels, ct).ConfigureAwait(false);

        var batch = new GradeImportBatch
        {
            SchoolYear = context.SchoolYear,
            CycleCode = context.CycleCode,
            Section = section,
            SubjectCode = subjectCode!,
            Semester = semester,
            FileName = review.FileName,
            SourceSha256 = sourceSha256,
            ActorUserId = context.ActorUserId,
            CreatedAt = _clock.GetUtcNow().UtcDateTime,
            Inserted = 0,
            Updated = 0,
        };
        int batchId = await _importStore.CreateBatchAsync(batch, ct).ConfigureAwait(false);
        foreach (GradeRecord record in records)
        {
            record.ImportBatchId = batchId;
        }

        IReadOnlyList<GradeWriteResult> writes =
            await _grades.SaveManyWithResultsAsync(records, ct).ConfigureAwait(false);
        if (writes.Count != records.Count)
        {
            // The store returns one result per staged cell. A mismatch means rows
            // were merged or lost; never write a ledger that disagrees with the data.
            throw new InvalidOperationException(
                $"The grade store returned {writes.Count} results for {records.Count} imported cells.");
        }

        var changes = new List<GradeImportChange>(writes.Count);
        foreach (GradeWriteResult write in writes)
        {
            changes.Add(new GradeImportChange
            {
                BatchId = batchId,
                GradeId = write.GradeId,
                Action = write.Action,
                OldGrade = write.OldGrade,
                OldAbsence = write.OldAbsence,
                NewGrade = write.NewGrade,
                NewAbsence = write.NewAbsence,
            });
        }

        await _importStore.AddChangesAsync(changes, ct).ConfigureAwait(false);
        int inserted = writes.Count(write => write.Action == GradeImportChangeActions.Insert);
        int updated = writes.Count(write => write.Action == GradeImportChangeActions.Update);
        await _importStore.CompleteBatchAsync(batchId, inserted, updated, ct).ConfigureAwait(false);

        return new ImportCommitResult(
            Kind,
            review.FileName,
            CommittedRows: writes.Count,
            SkippedRows: review.Rejects.Count,
            Rejects: review.Rejects,
            SaveState: ImportSaveState.FullySaved)
        {
            BatchId = batchId,
        };
    }

    private static Dictionary<string, ImportRow> LastRowByCode(IReadOnlyList<ImportRow> rows)
    {
        var byCode = new Dictionary<string, ImportRow>(StringComparer.OrdinalIgnoreCase);
        foreach (ImportRow row in rows)
        {
            string code = ImportNormalizer.NormalizeStudentCode(Value(row, "code"));
            if (code.Length > 0)
            {
                // Duplicate codes: the validator's last row wins, so the massar id
                // must come from that same row.
                byCode[code] = row;
            }
        }

        return byCode;
    }

    private static NotesCcAssessment? ResolveAssessment(GradeChange change)
    {
        if (!string.IsNullOrWhiteSpace(change.AssessmentCode))
        {
            return NotesCcAssessments.ResolveCode(change.AssessmentCode);
        }

        string normalized = ImportNormalizer.NormalizeKey(change.Assessment);
        return NotesCcAssessments.All.FirstOrDefault(assessment =>
            !assessment.IsIgnored
            && string.Equals(
                ImportNormalizer.NormalizeKey(assessment.HeaderAr),
                normalized,
                StringComparison.Ordinal));
    }

    private static long? MassarStudentId(ImportRow row)
    {
        string text = ImportNormalizer.Text(Value(row, "massar_id"));
        return long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long value)
            ? value
            : null;
    }

    private static string? MetadataValue(
        IReadOnlyDictionary<string, string?> metadata, string key) =>
        metadata.TryGetValue(key, out string? value) && !string.IsNullOrWhiteSpace(value)
            ? ImportNormalizer.Text(value)
            : null;

    private static string? Value(ImportRow row, string key) =>
        row.Values.TryGetValue(key, out string? value) ? value : null;
}
