// M11: import-center error contract. Spec: js/import-center/import-result-contract.js
// (CODE_MESSAGES keys), import-diagnostics-codes.js. Raw/technical errors never
// reach the UI; the renderer receives a stable code + Arabic message + explicit
// save-state flags (noRecordsSaved / partialCommit).
namespace Pencil2.Application.ImportCenter;

public static class ImportErrorCodes
{
    public const string SchoolYearMismatch = "SCHOOL_YEAR_MISMATCH";
    public const string InstitutionCodeMismatch = "INSTITUTION_CODE_MISMATCH";
    public const string CycleMismatch = "CYCLE_MISMATCH";
    public const string CycleSelectionRequired = "CYCLE_SELECTION_REQUIRED";
    public const string NoUsableCycle = "NO_USABLE_CYCLE";
    public const string UnknownStudentCodes = "UNKNOWN_STUDENT_CODES";
    public const string StudentsRequired = "STUDENTS_REQUIRED";
    public const string StudentsUnavailable = "STUDENTS_UNAVAILABLE";
    public const string TeachersUnavailable = "TEACHERS_UNAVAILABLE";
    public const string AssessmentUnresolved = "ASSESSMENT_UNRESOLVED";
    public const string InvalidGrade = "INVALID_GRADE";
    public const string DestinationContextUnavailable = "DESTINATION_CONTEXT_UNAVAILABLE";
    public const string DestinationYearMissing = "DESTINATION_YEAR_MISSING";
    public const string DestinationCycleMissing = "DESTINATION_CYCLE_MISSING";
    public const string TemplateUnknown = "TEMPLATE_UNKNOWN";
    public const string TemplateMismatch = "TEMPLATE_MISMATCH";
    public const string SemesterUnresolved = "SEMESTER_UNRESOLVED";
    public const string SubjectUnresolved = "SUBJECT_UNRESOLVED";
    public const string FileReadError = "FILE_READ_ERROR";
    public const string InvalidFileStructure = "INVALID_FILE_STRUCTURE";
    public const string EmptyFile = "EMPTY_FILE";
    public const string StudentImportInvalid = "STUDENT_IMPORT_INVALID";
    public const string DatabaseError = "DATABASE_ERROR";
    public const string ImportRollback = "IMPORT_ROLLBACK";
    public const string ImportUnavailable = "IMPORT_UNAVAILABLE";
    public const string AlreadyCommitted = "ALREADY_COMMITTED";
    public const string SourceChanged = "SOURCE_CHANGED";
    public const string StageExpired = "STAGE_EXPIRED";
    public const string Unknown = "UNKNOWN";
    public const string Forbidden = "FORBIDDEN";

    /// <summary>Localization keys for UI messages (resx, Arabic default). Never inline text.</summary>
    public static string MessageKey(string code) => $"Import_Error_{code}";
}

/// <summary>Save-state flags mirroring the Electron {noRecordsSaved, partialCommit} contract.</summary>
public enum ImportSaveState
{
    /// <summary>Nothing from this file was persisted (full rollback or pre-commit failure).</summary>
    NoneSaved,

    /// <summary>Some rows committed before failure; the review report must be checked first.</summary>
    PartiallySaved,

    /// <summary>All validated rows committed.</summary>
    FullySaved
}

public sealed record ImportFailure(
    string Code,
    ImportSaveState SaveState,
    string? FileName,
    IReadOnlyList<string> Details,
    string? TechnicalDetail = null);
