// M14 (optional, G0-gated): one-time Attadbir .mdb data importer.
// Clean-room rules (§14): owner-owned .mdb only; concept-level mapping from
// legacy-behavior/mapping.md; Jet is x86-only so reads go through an exported
// CSV set (via mdbtools or a 32-bit OleDb helper) — never linked in-process.
// Produces a reconciliation report (students/grades/absences counts) before any
// commit. French Attadbir table names map to OUR entity names, never copied.
namespace Pencil2.Infrastructure.AttadbirImport;

public enum AttadbirConcept
{
    Students,
    Schooling,
    SubjectGrades,
    TeacherSchedule,
    CorrespondenceOut,
    CorrespondenceIn
}

public sealed record AttadbirConceptMap(
    AttadbirConcept Concept,
    string TargetEntity,
    IReadOnlyDictionary<string, string> ColumnMap);

public static class AttadbirConceptMapping
{
    /// <summary>
    /// Concept-level map only. Source column keys are the owner's own .mdb
    /// columns as documented in legacy-behavior/mdb-schema.md.
    /// </summary>
    public static readonly IReadOnlyList<AttadbirConceptMap> Maps = new List<AttadbirConceptMap>
    {
        new(AttadbirConcept.Students, "Student", new Dictionary<string, string>
        {
            ["code"] = "StudentCode",
            ["nom"] = "LastName",
            ["prenom"] = "FirstName",
            ["naissance"] = "BirthDate",
        }),
        new(AttadbirConcept.Schooling, "Enrollment", new Dictionary<string, string>
        {
            ["code"] = "StudentCode",
            ["classe"] = "SectionCode",
            ["annee"] = "SchoolYear",
        }),
        new(AttadbirConcept.SubjectGrades, "Grade", new Dictionary<string, string>
        {
            ["code"] = "StudentCode",
            ["matiere"] = "SubjectCode",
            ["note"] = "Score",
        }),
        new(AttadbirConcept.TeacherSchedule, "TimetableEntry", new Dictionary<string, string>
        {
            ["prof"] = "TeacherKey",
            ["jour"] = "Day",
            ["heure"] = "Slot",
            ["classe"] = "SectionCode",
        }),
        new(AttadbirConcept.CorrespondenceOut, "Correspondence", new Dictionary<string, string>
        {
            ["ref"] = "Reference",
            ["dest"] = "Recipient",
            ["objet"] = "Subject",
        }),
        new(AttadbirConcept.CorrespondenceIn, "Correspondence", new Dictionary<string, string>
        {
            ["ref"] = "Reference",
            ["exp"] = "Sender",
            ["objet"] = "Subject",
        }),
    }.AsReadOnly();
}

public sealed record AttadbirReconciliation(
    IReadOnlyDictionary<AttadbirConcept, int> SourceCounts,
    IReadOnlyDictionary<AttadbirConcept, int> MappedCounts,
    IReadOnlyList<string> Rejects);

public interface IAttadbirImportService
{
    /// <summary>
    /// Import from a folder of per-concept CSV exports. Step 1 always produces
    /// the reconciliation report; commit happens only after owner sign-off.
    /// </summary>
    Task<AttadbirReconciliation> ReconcileAsync(string csvFolder, CancellationToken ct = default);

    Task<int> CommitAsync(string csvFolder, bool ownerSignedOff, CancellationToken ct = default);
}
