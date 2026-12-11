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
    public const string NotesCcInconsistent = "NOTESCC_INCONSISTENT";
    public const string UnknownStudentCodes = "UNKNOWN_STUDENT_CODES";
    public const string StudentsRequired = "STUDENTS_REQUIRED";
    public const string StudentsUnavailable = "STUDENTS_UNAVAILABLE";
    public const string GradesUnavailable = "GRADES_UNAVAILABLE";
    public const string AbsencesUnavailable = "ABSENCES_UNAVAILABLE";
    public const string TeachersUnavailable = "TEACHERS_UNAVAILABLE";
    public const string TimetableUnavailable = "TIMETABLE_UNAVAILABLE";
    public const string AssessmentUnresolved = "ASSESSMENT_UNRESOLVED";
    public const string AssessmentChanged = "ASSESSMENT_CHANGED";
    public const string InvalidGrade = "INVALID_GRADE";
    public const string InvalidAbsence = "INVALID_ABSENCE";
    public const string AbsenceWithMark = "ABSENCE_WITH_MARK";
    public const string AbsenceSummaryNotImportable = "ABSENCE_SUMMARY_NOT_IMPORTABLE";
    public const string UnknownStudent = "UNKNOWN_STUDENT";
    public const string ForeignCycle = "FOREIGN_CYCLE";
    public const string TransferIdentityConflict = "TRANSFER_IDENTITY_CONFLICT";
    public const string InvalidAbsenceNumber = "INVALID_ABSENCE_NUMBER";
    public const string AbsenceOutOfRange = "ABSENCE_OUT_OF_RANGE";
    public const string DuplicateStudentMonth = "DUPLICATE_STUDENT_MONTH";
    public const string InvalidMonth = "INVALID_MONTH";
    public const string SectionMismatch = "SECTION_MISMATCH";
    public const string ManualRowsOverwritten = "MANUAL_ROWS_OVERWRITTEN";
    public const string RosterGap = "ROSTER_GAP";
    public const string DayDetailDiffers = "DAY_DETAIL_DIFFERS";
    public const string DuplicateFile = "DUPLICATE_FILE";
    public const string GradeChangesUnconfirmed = "GRADE_CHANGES_UNCONFIRMED";
    public const string GradeUndoNotFound = "GRADE_UNDO_NOT_FOUND";
    public const string GradeUndoNotLatest = "GRADE_UNDO_NOT_LATEST";
    public const string GradeUndoAlreadyDone = "GRADE_UNDO_ALREADY_DONE";
    public const string GradeUndoConflict = "GRADE_UNDO_CONFLICT";
    public const string YearIdMismatch = "YEAR_ID_MISMATCH";
    public const string TeachingTypeUnsupported = "TEACHING_TYPE_UNSUPPORTED";
    public const string SubjectLabelMismatch = "SUBJECT_LABEL_MISMATCH";
    public const string AssessmentLabelMismatch = "ASSESSMENT_LABEL_MISMATCH";
    public const string StudentNameMismatch = "STUDENT_NAME_MISMATCH";
    public const string StudentSectionMismatch = "STUDENT_SECTION_MISMATCH";
    public const string SectionUnknown = "SECTION_UNKNOWN";
    public const string DuplicateGrade = "DUPLICATE_GRADE";
    public const string PprMissing = "PPR_MISSING";
    public const string PprInvalid = "PPR_INVALID";
    public const string PprDuplicate = "PPR_DUPLICATE";
    public const string PprStoredConflict = "PPR_STORED_CONFLICT";
    public const string TeacherNameMissing = "TEACHER_NAME_MISSING";
    public const string PprNotMinistryFile = "PPR_NOT_MINISTRY_FILE";
    public const string PprCycleEmpty = "PPR_CYCLE_EMPTY";
    public const string PprCycleUnknown = "PPR_CYCLE_UNKNOWN";
    public const string PprCycleNotInInstitution = "PPR_CYCLE_NOT_IN_INSTITUTION";
    public const string PprFunctionEmpty = "PPR_FUNCTION_EMPTY";
    public const string PprTeacherNoService = "PPR_TEACHER_NO_SERVICE";
    public const string PprDateOutOfRange = "PPR_DATE_OUT_OF_RANGE";
    public const string PprOtherSchool = "PPR_OTHER_SCHOOL";
    public const string PprNotInFile = "PPR_NOT_IN_FILE";
    public const string FetNotSolved = "FET_NOT_SOLVED";
    public const string FetUnsupportedFile = "FET_UNSUPPORTED_FILE";
    public const string FetUnsupportedMode = "FET_UNSUPPORTED_MODE";
    public const string FetCompanionMissing = "FET_COMPANION_MISSING";
    public const string FetCompanionMismatch = "FET_COMPANION_MISMATCH";
    public const string FetDayUnknown = "FET_DAY_UNKNOWN";
    public const string FetHourOutOfRange = "FET_HOUR_OUT_OF_RANGE";
    public const string FetSlotConflict = "FET_SLOT_CONFLICT";
    public const string FetActivityNoTeacher = "FET_ACTIVITY_NO_TEACHER";
    public const string FetTeacherUnmatched = "FET_TEACHER_UNMATCHED";
    public const string FetTeacherAmbiguous = "FET_TEACHER_AMBIGUOUS";
    public const string FetTeacherPlaceholder = "FET_TEACHER_PLACEHOLDER";
    public const string FetSubjectCodeUnknown = "FET_SUBJECT_CODE_UNKNOWN";
    public const string FetClassCycleUnknown = "FET_CLASS_CYCLE_UNKNOWN";
    public const string FetOtherCycleSkipped = "FET_OTHER_CYCLE_SKIPPED";
    public const string FetReplacesExisting = "FET_REPLACES_EXISTING";
    public const string CsvInvalidEncoding = "CSV_INVALID_ENCODING";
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
    public const string StageCapacityExceeded = "STAGE_CAPACITY_EXCEEDED";
    public const string Unknown = "UNKNOWN";
    public const string Forbidden = "FORBIDDEN";

    /// <summary>
    /// The attempt exists, but its write outcome could not be decided. The row stays
    /// <c>Started</c>. This is not a confirmed save failure and not a reason to retry automatically.
    /// </summary>
    public const string AttemptOutcomeUnconfirmed = "ATTEMPT_OUTCOME_UNCONFIRMED";

    /// <summary>
    /// Recovery proved the previous executor cannot still run and that this attempt
    /// has no committed write. Recorded only on the <c>Interrupted</c> transition.
    /// </summary>
    public const string ExecutorInterrupted = "EXECUTOR_INTERRUPTED";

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
    string? TechnicalDetail = null)
{
    /// <summary>
    /// Set when the only blockers are a school-year and/or cycle mismatch, so the
    /// App layer may offer the one-click destination switch (R4.2). The pipeline
    /// itself never switches.
    /// </summary>
    public DestinationSwitch? Switch { get; init; }

    /// <summary>
    /// Durable import attempt identity when an attempt was created before failure.
    /// </summary>
    public long? ImportBatchId { get; init; }

    /// <summary>
    /// False when <see cref="ImportBatchId"/> still refers to a <c>Started</c> attempt
    /// because the outcome could not be decided. <see cref="SaveState"/> is not evidence
    /// in that case. True for a refusal or save failure whose terminal row was recorded.
    /// </summary>
    public bool OutcomeConfirmed { get; init; } = true;
}
