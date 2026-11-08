// Pencil2 — metadata keys the NotesCC reader adds to the pipeline's SheetMetadata.
// Kept in Application so the preflight, mappings and view-models share one spelling.

namespace Pencil2.Application.ImportCenter.NotesCc;

public static class NotesCcMetadataKeys
{
    public const string SchoolCode = "massar.schoolCode";
    public const string ClassId = "massar.classId";
    public const string TeachingType = "massar.teachingType";
    public const string SubjectCode = "massar.subjectCode";
    public const string YearId = "massar.yearId";
    public const string LevelCode = "massar.levelCode";
    public const string SchoolName = "massar.schoolName";
    public const string LevelLabel = "massar.levelLabel";
    public const string Section = "massar.section";
    public const string Teacher = "massar.teacher";
    public const string Session = "massar.session";
    public const string SubjectLabel = "massar.subjectLabel";
    public const string YearLabel = "massar.yearLabel";
    public const string Markers = "massar.markers";
    public const string AssessmentHeaders = "massar.assessmentHeaders";

    // Existing preflight keys, kept in sync with the reader's metadata.
    public const string SchoolYear = "schoolYear";
    public const string Level = "level";
    public const string ClassSection = "section";
    public const string SchoolNameLegacy = "school_name";
}
