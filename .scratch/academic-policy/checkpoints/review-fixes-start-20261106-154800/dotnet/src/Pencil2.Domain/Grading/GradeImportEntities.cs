// Pencil2 — NotesCC grade import provenance (design §6.1).
// One batch per committed file; one change row per inserted or updated cell, kept
// after a successful undo so the history stays auditable.

namespace Pencil2.Domain.Grading;

/// <summary>Committed grade import file (grade_import_batches).</summary>
public sealed class GradeImportBatch
{
    public int Id { get; set; }

    public string SchoolYear { get; set; } = string.Empty;

    public string CycleCode { get; set; } = string.Empty;

    public string? Section { get; set; }

    public string SubjectCode { get; set; } = string.Empty;

    public string? Semester { get; set; }

    public string FileName { get; set; } = string.Empty;

    public string? SourceSha256 { get; set; }

    public long? ActorUserId { get; set; }

    public DateTime CreatedAt { get; set; }

    public int Inserted { get; set; }

    public int Updated { get; set; }

    public DateTime? UndoneAt { get; set; }
}

public static class GradeImportChangeActions
{
    public const string Insert = "insert";
    public const string Update = "update";

    public static readonly IReadOnlyList<string> All = [Insert, Update];
}

/// <summary>One inserted/updated cell in a committed batch (grade_import_changes).</summary>
public sealed class GradeImportChange
{
    public int Id { get; set; }

    public int BatchId { get; set; }

    public int GradeId { get; set; }

    public string Action { get; set; } = string.Empty;

    public double? OldGrade { get; set; }

    public string? OldAbsence { get; set; }

    public double? NewGrade { get; set; }

    public string? NewAbsence { get; set; }
}
