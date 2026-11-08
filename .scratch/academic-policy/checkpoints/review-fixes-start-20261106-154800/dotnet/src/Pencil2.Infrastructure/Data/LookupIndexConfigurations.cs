// Step 3 (Enforcement): query composite indexes. Unlike the FK configs, these
// are registered on the production model immediately (MODEL3 region in
// Pencil2DbContext.Modules.cs): they reference only already-mapped entities.
// Dedupe note: the new students composites leftmost-subsume the old
// (school_year, cycle_code) index; it was removed from
// StudentEntityConfiguration at merge.

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Students;

namespace Pencil2.Infrastructure.Data;

/// <summary>
/// Roster composites: (year, cycle, section) serves the cycle-scoped roster
/// load + section ordering; (year, cycle, status) serves GetByStatus.
/// </summary>
public sealed class StudentLookupIndexConfiguration : IEntityTypeConfiguration<Student>
{
    public void Configure(EntityTypeBuilder<Student> builder)
    {
        // --- STEP3-IDX-BEGIN (owned by Step 3; keep at merge) ---
        builder.HasIndex(e => new { e.SchoolYear, e.CycleCode, e.Section });
        builder.HasIndex(e => new { e.SchoolYear, e.CycleCode, e.Status });
        // --- STEP3-IDX-END ---
    }
}

/// <summary>Year + student-code lookups for absence reads and year clears.</summary>
public sealed class AbsenceLookupIndexConfiguration : IEntityTypeConfiguration<Absence>
{
    public void Configure(EntityTypeBuilder<Absence> builder)
    {
        // --- STEP3-IDX-BEGIN (owned by Step 3; keep at merge) ---
        builder.HasIndex(e => new { e.SchoolYear, e.StudentCode });
        // --- STEP3-IDX-END ---
    }
}

/// <summary>Year + student-code lookups for correspondence reads.</summary>
public sealed class CorrespondenceLookupIndexConfiguration : IEntityTypeConfiguration<CorrespondenceLetter>
{
    public void Configure(EntityTypeBuilder<CorrespondenceLetter> builder)
    {
        // --- STEP3-IDX-BEGIN (owned by Step 3; keep at merge) ---
        builder.HasIndex(e => new { e.SchoolYear, e.StudentCode });
        // --- STEP3-IDX-END ---
    }
}
